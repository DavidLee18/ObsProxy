using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

var builder = WebApplication.CreateBuilder(args);
var OBS_CMD_PATH = Environment.GetEnvironmentVariable("OBS_CMD_PATH");
var OBS_WS_PORT = Environment.GetEnvironmentVariable("OBS_WS_PORT");
var OBS_WS_PW = Environment.GetEnvironmentVariable("OBS_WS_PW");
var OBS_PROXY_PORT = Environment.GetEnvironmentVariable("OBS_PROXY_PORT");

if (string.IsNullOrEmpty(OBS_CMD_PATH) || string.IsNullOrEmpty(OBS_WS_PORT) || string.IsNullOrEmpty(OBS_WS_PW) || string.IsNullOrEmpty(OBS_PROXY_PORT))
{
	throw new Exception("Missing environment variables");
}

builder.WebHost.UseUrls($"http://0.0.0.0:{OBS_PROXY_PORT}");
builder.Host.UseWindowsService();
builder.Services.AddControllers();
builder.Services.AddHostedService<ObsProxy.KeepObsCleanService>();
if (System.OperatingSystem.IsWindows())
{
	builder.Logging.AddEventLog(settings =>
	{
		settings.SourceName = "ObsProxyService";
	});
}
;
var app = builder.Build();

app.Logger.LogInformation("Starting ObsProxy on port {Port}; obs-cmd path is {CmdPath}", OBS_PROXY_PORT, OBS_CMD_PATH);

// Run obs-cmd with the given subcommand arguments, returning its output or the error.
// ArgumentList is used (not a single Arguments string) so names with spaces are
// escaped correctly and there is no shell-injection surface.
IResult RunObs(params string[] obsArgs)
{
	var psi = new ProcessStartInfo
	{
		FileName = OBS_CMD_PATH,
		UseShellExecute = false,
		RedirectStandardOutput = true,
		RedirectStandardError = true,
	};
	psi.ArgumentList.Add("-w");
	psi.ArgumentList.Add($"obsws://localhost:{OBS_WS_PORT}/{OBS_WS_PW}");
	foreach (var a in obsArgs)
	{
		psi.ArgumentList.Add(a);
	}

	var p = Process.Start(psi);
	if (p == null)
	{
		return Results.InternalServerError("process spawn failed");
	}
	p.WaitForExit();
	string err = p.StandardError.ReadToEnd();
	string outp = p.StandardOutput.ReadToEnd();
	p.Dispose();
	return err.Length > 0 ? Results.InternalServerError(err) : Results.Ok(outp);
}

// --- Info -------------------------------------------------------------------
app.MapGet("/info", () => RunObs("info"));

// --- Scene ------------------------------------------------------------------
app.MapGet("/scene/current", () => RunObs("scene", "current"));
app.MapPost("/scene/switch", (ObsProxy.ScenePack r) => RunObs("scene", "switch", r.Scene));

// --- Scene collection -------------------------------------------------------
app.MapGet("/scene-collection/current", () => RunObs("scene-collection", "current"));
app.MapPost("/scene-collection/switch", (ObsProxy.CollectionPack r) => RunObs("scene-collection", "switch", r.Collection));

// --- Streaming --------------------------------------------------------------
app.MapPost("/streaming/start", () => RunObs("streaming", "start"));
app.MapPost("/streaming/stop", () => RunObs("streaming", "stop"));
app.MapPost("/streaming/toggle", () => RunObs("streaming", "toggle"));
app.MapGet("/streaming/status", () => RunObs("streaming", "status"));

// --- Audio ------------------------------------------------------------------
app.MapPost("/audio/mute", (ObsProxy.DevicePack r) => RunObs("audio", "mute", r.Device));
app.MapPost("/audio/unmute", (ObsProxy.DevicePack r) => RunObs("audio", "unmute", r.Device));
app.MapPost("/audio/toggle", (ObsProxy.DevicePack r) => RunObs("audio", "toggle", r.Device));
app.MapPost("/audio/status", (ObsProxy.DevicePack r) => RunObs("audio", "status", r.Device));

// --- Scene items (show = enable, hide = disable) ----------------------------
app.MapPost("/scene-item/show", (ObsProxy.SceneItemPack r) => RunObs("scene-item", "enable", r.Scene, r.Source));
app.MapPost("/scene-item/hide", (ObsProxy.SceneItemPack r) => RunObs("scene-item", "disable", r.Scene, r.Source));
app.MapPost("/scene-item/toggle", (ObsProxy.SceneItemPack r) => RunObs("scene-item", "toggle", r.Scene, r.Source));

app.Run();

namespace ObsProxy
{
	public record ScenePack(string Scene);
	public record CollectionPack(string Collection);
	public record DevicePack(string Device);
	public record SceneItemPack(string Scene, string Source);

	public class KeepObsCleanService(ILogger<KeepObsCleanService> logger) : BackgroundService
	{
		private readonly ILogger<KeepObsCleanService> _logger = logger;
		private string SENTINEL_PATH
		{
			get
			{
				string roamingAppDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
				return Path.Combine(roamingAppDataPath, "obs-studio", ".sentinel");
			}
		}

		protected override async Task ExecuteAsync(CancellationToken stoppingToken)
		{
			_logger.LogInformation("KeepObsCleanService is starting.");
			stoppingToken.Register(() => _logger.LogInformation("KeepObsCleanService is stopping."));

			while (!stoppingToken.IsCancellationRequested)
			{
				if (Process.GetProcessesByName("obs64.exe").Length == 0)
				{
					_logger.LogWarning("OBS is not running. Attempting to clean the remnants.");
					try
					{
						if (Directory.Exists(SENTINEL_PATH))
						{
							_logger.LogInformation("Sentinel directory exists at {path}. Deleting it to allow OBS to start.", SENTINEL_PATH);
							Directory.Delete(SENTINEL_PATH, true);
						}
					}
					catch (Exception ex)
					{
						_logger.LogError(ex, "Exception occurred while trying to start OBS");
					}
				}
				await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
			}
			_logger.LogInformation("KeepObsUpService has stopped.");
		}
	}
}
