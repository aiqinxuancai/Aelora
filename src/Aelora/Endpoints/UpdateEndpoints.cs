using Aelora.Services;
namespace Aelora.Endpoints;

public static class UpdateEndpoints
{
    public static void MapUpdates(this RouteGroupBuilder api)
    {
        api.MapGet("/update", (UpdateService updates) => updates.Status());
        api.MapPost("/update/check", (UpdateService updates, CancellationToken ct) => updates.Check(manual: true, ct));
        api.MapPost("/update/download", (UpdateService updates) => updates.StartDownload());
        api.MapPost("/update/install", (UpdateService updates) => updates.Install());
    }
}
