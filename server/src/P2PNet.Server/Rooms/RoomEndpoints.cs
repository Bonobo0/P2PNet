using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using P2PNet.Server.Auth;
using P2PNet.Server.Http;
using P2PNet.Server.Udp;

namespace P2PNet.Server.Rooms;

public sealed record CreateRoomRequest(
    string? Name,
    int? MaxPlayers,
    bool? IsVisible,
    bool? IsOpen,
    string? Password,
    Dictionary<string, string>? Metadata)
{
    public CreateRoomSpec ToSpec() => new(Name, MaxPlayers, IsVisible, IsOpen, Password, Metadata);
}

public sealed record JoinRoomRequest(string? Code, string? Password);

public sealed record QuickJoinRequest(Dictionary<string, string>? Filter, CreateRoomRequest? CreateIfNone);

public sealed record UdpEndpointDto(string Host, int Port);

public sealed record JoinTicketResponse(RoomInfo Room, string JoinTicket, int ExpiresIn, UdpEndpointDto Udp);

public sealed record RoomListResponse(IReadOnlyList<RoomInfo> Rooms, int Total, int Offset, int Limit);

public static class RoomEndpoints
{
    public static IEndpointRouteBuilder MapRoomEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/rooms").RequireAuthorization().RequireRateLimiting(RateLimiting.PlayerPolicy);

        group.MapPost("", (CreateRoomRequest? body, ClaimsPrincipal user, RoomManager rooms, UdpEndpointInfo udp, HttpContext context, TimeProvider time) =>
        {
            var outcome = rooms.Create((body ?? new CreateRoomRequest(null, null, null, null, null, null)).ToSpec(), user.AccountId(), user.DisplayName());
            return ToResult(outcome, udp, context, time, created: true);
        });

        group.MapGet("", ([FromQuery] int? offset, [FromQuery] int? limit, [FromQuery] string[]? meta, RoomManager rooms) =>
        {
            var filter = ParseMetaFilter(meta, out string? error);
            if (error != null) return ApiError.BadRequest(error);
            int off = Math.Max(0, offset ?? 0);
            int lim = Math.Clamp(limit ?? RoomOptions.DefaultListLimit, 1, RoomOptions.MaxListLimit);
            var list = rooms.ListPublic(filter, off, lim, out int total);
            return Results.Ok(new RoomListResponse(list, total, off, lim));
        });

        group.MapPost("/join", (JoinRoomRequest? body, ClaimsPrincipal user, RoomManager rooms, UdpEndpointInfo udp, HttpContext context, TimeProvider time) =>
        {
            if (string.IsNullOrWhiteSpace(body?.Code)) return ApiError.BadRequest("code is required");
            var outcome = rooms.JoinByCode(body.Code, body.Password, user.AccountId(), user.DisplayName());
            return ToResult(outcome, udp, context, time, created: false);
        }).RequireRoomJoinIpRateLimiting();

        group.MapPost("/quick-join", (QuickJoinRequest? body, ClaimsPrincipal user, RoomManager rooms, UdpEndpointInfo udp, HttpContext context, TimeProvider time) =>
        {
            if (body?.Filter is not null)
            {
                string? error = RoomMetadata.Validate(body.Filter);
                if (error != null) return ApiError.BadRequest(error);
            }
            var outcome = rooms.QuickJoin(body?.Filter, body?.CreateIfNone?.ToSpec(), user.AccountId(), user.DisplayName());
            return ToResult(outcome, udp, context, time, created: false);
        });

        return app;
    }

    private static IResult ToResult(JoinOutcome outcome, UdpEndpointInfo udp, HttpContext context, TimeProvider time, bool created)
    {
        if (!outcome.Succeeded)
        {
            string message = outcome.Message ?? "request failed";
            return outcome.Error switch
            {
                RoomError.InvalidArgument => ApiError.BadRequest(message),
                RoomError.RoomNotFound => ApiError.NotFound("room_not_found", message),
                RoomError.NoRoomAvailable => ApiError.NotFound("no_room_available", message),
                RoomError.WrongPassword => ApiError.Forbidden("wrong_password", message),
                RoomError.Banned => ApiError.Forbidden("banned", message),
                RoomError.RoomFull => ApiError.Conflict("room_full", message),
                RoomError.RoomClosed => ApiError.Conflict("room_closed", message),
                RoomError.PasswordLocked => RateLimited(context, outcome.RetryAfter, message),
                RoomError.TooManyRooms => Results.Json(new ApiError("too_many_rooms", message), statusCode: StatusCodes.Status429TooManyRequests),
                _ => ApiError.BadRequest(message),
            };
        }

        var ticket = outcome.Ticket!;
        int expiresIn = Math.Max(0, (int)(ticket.ExpiresAt - time.GetUtcNow()).TotalSeconds);
        var response = new JoinTicketResponse(outcome.Room!, ticket.Token, expiresIn, new UdpEndpointDto(udp.ResolveHost(context), udp.PublicPort));
        return created ? Results.Json(response, statusCode: StatusCodes.Status201Created) : Results.Ok(response);
    }

    private static IResult RateLimited(HttpContext context, TimeSpan? retryAfter, string message)
    {
        if (retryAfter is { } wait)
            context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.Json(new ApiError("rate_limited", message), statusCode: StatusCodes.Status429TooManyRequests);
    }

    /// <summary>meta=key:value 쿼리 파라미터를 필터 사전으로 바꿉니다.</summary>
    internal static Dictionary<string, string>? ParseMetaFilter(string[]? meta, out string? error)
    {
        error = null;
        if (meta is null || meta.Length == 0) return null;
        var filter = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in meta)
        {
            int colon = item.IndexOf(':');
            if (colon <= 0)
            {
                error = "meta filter must be key:value";
                return null;
            }
            filter[item[..colon]] = item[(colon + 1)..];
        }
        error = RoomMetadata.Validate(filter);
        return error is null ? filter : null;
    }
}
