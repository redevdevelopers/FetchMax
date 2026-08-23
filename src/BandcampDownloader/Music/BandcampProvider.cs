using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BandcampDownloader.Bandcamp.Download;
using BandcampDownloader.Model;
using BandcampDownloader.Settings;

namespace BandcampDownloader.Music;

/// <summary>
/// Music provider for Bandcamp. Resolves album/track/artist URLs into albums and
/// reports the audio qualities Bandcamp makes available.
/// </summary>
internal sealed class BandcampProvider : IMusicProvider
{
    private readonly IAlbumUrlRetriever _albumUrlRetriever;
    private readonly IAlbumInfoRetriever _albumInfoRetriever;
    private readonly IUserSettings _userSettings;

    public string Id => "bandcamp";

    public event DownloadProgressChangedEventHandler DownloadProgressChanged;

    public BandcampProvider(IAlbumUrlRetriever albumUrlRetriever, IAlbumInfoRetriever albumInfoRetriever, ISettingsService settingsService)
    {
        _albumUrlRetriever = albumUrlRetriever;
        _albumInfoRetriever = albumInfoRetriever;
        _userSettings = settingsService.GetUserSettings();

        _albumUrlRetriever.DownloadProgressChanged += OnDownloadProgressChanged;
        _albumInfoRetriever.DownloadProgressChanged += OnDownloadProgressChanged;
    }

    public bool CanResolve(Uri url)
    {
        return url.Host.EndsWith("bandcamp.com", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyCollection<Album>> ResolveAsync(string input, CancellationToken cancellationToken)
    {
        var albumsUrls = await _albumUrlRetriever.RetrieveAlbumsUrlsAsync(input, _userSettings.DownloadArtistDiscography, cancellationToken).ConfigureAwait(false);
        return await _albumInfoRetriever.GetAlbumsAsync(albumsUrls, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyCollection<AudioQuality>> GetAvailableQualitiesAsync(Album album, CancellationToken cancellationToken)
    {
        // Bandcamp only streams 128 kbps MP3 to non-purchasers. Purchased-download
        // qualities (FLAC, MP3-320, ...) will be added by the authenticated flow.
        return Task.FromResult<IReadOnlyCollection<AudioQuality>>([AudioQuality.Mp3_128]);
    }

    private void OnDownloadProgressChanged(object sender, DownloadProgressChangedArgs eventArgs)
    {
        DownloadProgressChanged?.Invoke(sender, eventArgs);
    }
}
