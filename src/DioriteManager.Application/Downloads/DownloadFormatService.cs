using DioriteManager.Application.Settings;

namespace DioriteManager.Application.Downloads;

public sealed class DownloadFormatService(IYtDlpFormatProbe formatProbe, IAppSettingsService settingsService)
    : IDownloadFormatService
{
    public async Task<YtDlpFormatCatalog> GetAvailableFormatsAsync(
        string videoUrl,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsService.LoadAsync(cancellationToken).ConfigureAwait(false);
        return await formatProbe.GetVideoFormatsAsync(videoUrl, settings.YtDlpPath, cancellationToken)
            .ConfigureAwait(false);
    }
}
