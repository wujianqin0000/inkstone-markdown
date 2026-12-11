using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Inkstone;

// A startup probe never interrupts reading, and never downloads or installs anything.
public sealed class StartupUpdateChecker(UpdateService service)
{
    private bool checkedOnce;
    public async Task<UpdateManifest?> CheckOnceAsync(CancellationToken cancellation = default)
    {
        if (checkedOnce) return null;
        checkedOnce = true;
        try
        {
            var source = UpdateService.ReadSource();
            if (string.IsNullOrWhiteSpace(source)) return null;
            var manifest = await service.CheckAsync(source, cancellation);
            return !cancellation.IsCancellationRequested && source == UpdateService.ReadSource() && UpdateService.IsNewer(manifest) ? manifest : null;
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or JsonException or ArgumentException)
        {
            // Manual checking retains detailed errors; startup checking stays quiet offline.
            return null;
        }
    }
}
