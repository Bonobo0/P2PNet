namespace P2PNet.Server.Http;

/// <summary>모든 API 오류 응답 본문: { "error": "code", "message": "..." }.</summary>
public sealed record ApiError(string Error, string Message)
{
    public static IResult BadRequest(string message) => Results.Json(new ApiError("invalid_request", message), statusCode: StatusCodes.Status400BadRequest);
    public static IResult Unauthorized(string code, string message) => Results.Json(new ApiError(code, message), statusCode: StatusCodes.Status401Unauthorized);
    public static IResult Forbidden(string code, string message) => Results.Json(new ApiError(code, message), statusCode: StatusCodes.Status403Forbidden);
    public static IResult NotFound(string code, string message) => Results.Json(new ApiError(code, message), statusCode: StatusCodes.Status404NotFound);
    public static IResult Conflict(string code, string message) => Results.Json(new ApiError(code, message), statusCode: StatusCodes.Status409Conflict);
}
