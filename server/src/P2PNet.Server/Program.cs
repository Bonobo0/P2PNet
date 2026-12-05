using P2PNet.Server;

var builder = WebApplication.CreateBuilder(args);
builder.AddP2PNetServer();

var app = builder.Build();
app.UseP2PNetServer();
app.Run();

/// <summary>WebApplicationFactory에서 진입점을 찾을 수 있게 공개합니다.</summary>
public partial class Program;
