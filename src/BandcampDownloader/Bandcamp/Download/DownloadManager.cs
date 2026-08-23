using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using BandcampDownloader.Audio;
using BandcampDownloader.Helpers;
using BandcampDownloader.IO;
using BandcampDownloader.Model;
using BandcampDownloader.Music;
using BandcampDownloader.Settings;
using Downloader;
using NLog;

namespace BandcampDownloader.Bandcamp.Download;

internal interface IDownloadManager
{
    Task InitializeAsync(string inputUrls, CancellationToken cancellationToken);
    Task StartDownloadsAsync(CancellationToken cancellationToken);
    long GetTotalBytesReceived();
    long GetTotalBytesToDownload();
    int GetTotalFilesCountReceived();
    int GetTotalFilesCountToDownload();
    event DownloadProgressChangedEventHandler DownloadProgressChanged;
}

internal sealed class DownloadManager : IDownloadManager
{
    private readonly IPlaylistCreator _playlistCreator;
    private readonly ITagService _tagService;
    private readonly ITrackFileService _trackFileService;
    private readonly IProviderRegistry _providerRegistry;
    private readonly IResilienceService _resilienceService;
    private readonly IImageService _imageService;
    private readonly IUserSettings _userSettings;
    private readonly Logger _logger = LogManager.GetCurrentClassLogger();
    private bool _isInitialized;
    private IReadOnlyCollection<TrackFile> _downloadingFiles;
    private IReadOnlyCollection<Album> _albums;

    public event DownloadProgressChangedEventHandler DownloadProgressChanged;

    public DownloadManager(IPlaylistCreator playlistCreator, ITagService tagService, IResilienceService resilienceService, ITrackFileService trackFileService, IProviderRegistry providerRegistry, IImageService imageService, ISettingsService settingsService)
    {
        _playlistCreator = playlistCreator;
        _tagService = tagService;
        _resilienceService = resilienceService;
        _trackFileService = trackFileService;
        _providerRegistry = providerRegistry;
        _imageService = imageService;
        _userSettings = settingsService.GetUserSettings();

        foreach (var provider in _providerRegistry.All)
        {
            provider.DownloadProgressChanged += OnDownloadProgressChanged;
        }

        _trackFileService.DownloadProgressChanged += OnDownloadProgressChanged;
    }

    private void OnDownloadProgressChanged(object sender, DownloadProgressChangedArgs eventArgs)
    {
        DownloadProgressChanged?.Invoke(sender, eventArgs);
    }

    public async Task InitializeAsync(string inputUrls, CancellationToken cancellationToken)
    {
        var provider = ResolveProvider(inputUrls);
        _albums = await provider.ResolveAsync(inputUrls, cancellationToken).ConfigureAwait(false);
        _downloadingFiles = await _trackFileService.GetFilesToDownloadAsync(_albums, cancellationToken).ConfigureAwait(false);

        _isInitialized = true;
    }

    private IMusicProvider ResolveProvider(string inputUrls)
    {
        var firstLine = inputUrls
            .Split([Environment.NewLine], StringSplitOptions.RemoveEmptyEntries)
            .Select(o => o.Trim())
            .FirstOrDefault(o => !string.IsNullOrEmpty(o));

        if (firstLine != null && Uri.TryCreate(firstLine, UriKind.Absolute, out var url))
        {
            return _providerRegistry.ResolveProvider(url);
        }

        return _providerRegistry.All.First();
    }

    public async Task StartDownloadsAsync(CancellationToken cancellationToken)
    {
        try
        {
            ThrowIfNotInitialized();

            var parallelOptions = new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = _userSettings.MaxConcurrentAlbumsDownloads,
            };

            await Parallel.ForEachAsync(
                _albums,
                parallelOptions,
                async (album, ct) =>
                {
                    await DownloadAlbumAsync(album, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        finally
        {
            _isInitialized = false;
        }
    }

    public long GetTotalBytesReceived()
    {
        return _downloadingFiles.Sum(f => f.BytesReceived);
    }

    public long GetTotalBytesToDownload()
    {
        return _downloadingFiles.Sum(f => f.Size);
    }

    public int GetTotalFilesCountToDownload()
    {
        return _downloadingFiles.Count;
    }

    public int GetTotalFilesCountReceived()
    {
        return _downloadingFiles.Count(f => f.Downloaded);
    }

    private void ThrowIfNotInitialized()
    {
        if (!_isInitialized)
        {
            throw new InvalidOperationException($"{nameof(DownloadManager)} has not been initialized.");
        }
    }

    private async Task DownloadAlbumAsync(Album album, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Create a directory to save track files
        try
        {
            Directory.CreateDirectory(album.Path);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Could not create album directory");
            DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs("An error occurred when creating the album folder. Make sure you have the rights to write files in the folder you chose", DownloadProgressChangedLevel.Error));
            return;
        }

        byte[] inTagsArtwork = null;

        // Download artwork
        if ((_userSettings.SaveCoverArtInTags || _userSettings.SaveCoverArtInFolder) && album.HasArtwork)
        {
            var artwork = await DownloadCoverArtAsync(album, cancellationToken).ConfigureAwait(false);

            // Save artwork to folder
            if (_userSettings.SaveCoverArtInFolder && artwork != null)
            {
                await SaveCoverArtToFolder(album, artwork, cancellationToken).ConfigureAwait(false);
            }

            // Prepare artwork for tags
            if (_userSettings.SaveCoverArtInTags && artwork != null)
            {
                inTagsArtwork = await PrepareCoverArtForTags(artwork, cancellationToken).ConfigureAwait(false);
            }
        }

        // Download & tag tracks
        var downloadedTracksCount = 0;

        var parallelOptions = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = _userSettings.MaxConcurrentTracksDownloads,
        };

        await Parallel.ForEachAsync(
            album.Tracks,
            parallelOptions,
            async (track, ct) =>
            {
                var trackDownloaded = await DownloadAndTagTrackAsync(album, track, inTagsArtwork, ct).ConfigureAwait(false);
                if (trackDownloaded)
                {
                    Interlocked.Increment(ref downloadedTracksCount);
                }
            }).ConfigureAwait(false);

        // Create playlist file
        if (_userSettings.CreatePlaylist)
        {
            await _playlistCreator.SavePlaylistToFileAsync(album, cancellationToken).ConfigureAwait(false);
            DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Saved playlist for album \"{album.Title}\"", DownloadProgressChangedLevel.IntermediateSuccess));
        }

        if (album.Tracks.Count == downloadedTracksCount)
        {
            DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Successfully downloaded album \"{album.Title}\"", DownloadProgressChangedLevel.Success));
        }
        else
        {
            DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Finished downloading album \"{album.Title}\". Some tracks were not downloaded", DownloadProgressChangedLevel.Success));
        }
    }

    private async Task SaveCoverArtToFolder(Album album, byte[] artwork, CancellationToken cancellationToken)
    {
        var inFolderArtwork = artwork;
        if (_userSettings.CoverArtInFolderResize)
        {
            inFolderArtwork = await _imageService.ResizeImage(inFolderArtwork, _userSettings.CoverArtInFolderMaxSize, _userSettings.CoverArtInFolderMaxSize, cancellationToken).ConfigureAwait(false);
        }

        if (_userSettings.CoverArtInFolderConvertToJpg)
        {
            inFolderArtwork = await _imageService.ConvertToJpegAsync(inFolderArtwork, cancellationToken).ConfigureAwait(false);
        }

        await File.WriteAllBytesAsync(album.ArtworkPath, inFolderArtwork, cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte[]> PrepareCoverArtForTags(byte[] artwork, CancellationToken cancellationToken)
    {
        var inTagsArtwork = artwork;
        if (_userSettings.CoverArtInTagsResize)
        {
            inTagsArtwork = await _imageService.ResizeImage(inTagsArtwork, _userSettings.CoverArtInTagsMaxSize, _userSettings.CoverArtInTagsMaxSize, cancellationToken).ConfigureAwait(false);
        }

        if (_userSettings.CoverArtInTagsConvertToJpg)
        {
            inTagsArtwork = await _imageService.ConvertToJpegAsync(inTagsArtwork, cancellationToken).ConfigureAwait(false);
        }

        return inTagsArtwork;
    }

    /// <summary>
    /// Downloads and tags a track. Returns true if the track has been correctly downloaded; false otherwise.
    /// </summary>
    /// <param name="album">The album of the track to download.</param>
    /// <param name="track">The track to download.</param>
    /// <param name="artwork">The cover art.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    private async Task<bool> DownloadAndTagTrackAsync(Album album, Track track, byte[] artwork, CancellationToken cancellationToken)
    {
        var tries = 0;
        var trackDownloaded = false;

        TrackFile currentFile;
        try
        {
            currentFile = _downloadingFiles.First(f => f.Url == track.Mp3Url);
        }
        catch (Exception ex)
        {
            _logger.Error(ex);
            throw;
        }

        if (File.Exists(track.Path))
        {
            var length = new FileInfo(track.Path).Length;
            if (currentFile.Size > length - currentFile.Size * _userSettings.AllowedFileSizeDifference &&
                currentFile.Size < length + currentFile.Size * _userSettings.AllowedFileSizeDifference)
            {
                DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Track already exists within allowed file size range: track \"{Path.GetFileName(track.Path)}\" from album \"{album.Title}\" - Skipping download!", DownloadProgressChangedLevel.IntermediateSuccess));
                return false;
            }
        }

        do
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (track.Path == null)
            {
                throw new InvalidOperationException("Track path is null");
            }

            var downloadService = new DownloadService();
            var downloadSucceeded = false;
            Exception downloadError = null;

            // Update progress bar when downloading
            downloadService.DownloadProgressChanged += (_, args) =>
            {
                currentFile.BytesReceived = args.ReceivedBytesSize;
            };

            // The Downloader library does not throw when a download fails or is cancelled:
            // it reports the outcome through the DownloadFileCompleted event instead.
            downloadService.DownloadFileCompleted += (_, args) =>
            {
                downloadError = args.Error;
                downloadSucceeded = args.Error == null && !args.Cancelled;
            };

            // Start download
            try
            {
                DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Downloading track \"{track.Title}\" from url: {track.Mp3Url}", DownloadProgressChangedLevel.VerboseInfo));
                await downloadService.DownloadFileTaskAsync(track.Mp3Url, track.Path, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested(); // See https://github.com/bezzad/Downloader/issues/203
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                downloadError = ex;
                downloadSucceeded = false;
            }

            if (downloadSucceeded)
            {
                trackDownloaded = true;
                DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Downloaded track \"{track.Title}\" from url: {track.Mp3Url}", DownloadProgressChangedLevel.VerboseInfo));
            }
            else
            {
                _logger.Error(downloadError, "Unable to download track \"{0}\" from album \"{1}\"", Path.GetFileName(track.Path), album.Title);

                if (tries + 1 < _userSettings.DownloadMaxTries)
                {
                    DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Unable to download track \"{Path.GetFileName(track.Path)}\" from album \"{album.Title}\". Try {tries + 1} of {_userSettings.DownloadMaxTries}", DownloadProgressChangedLevel.Warning));
                }
                else
                {
                    DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Unable to download track \"{Path.GetFileName(track.Path)}\" from album \"{album.Title}\". Hit max retries of {_userSettings.DownloadMaxTries}", DownloadProgressChangedLevel.Error));
                }
            }

            if (trackDownloaded)
            {
                if (_userSettings.ModifyTags ||
                    (_userSettings.SaveCoverArtInTags && artwork != null))
                {
                    try
                    {
                        _tagService.SaveTagsInTrack(track, album, artwork, cancellationToken);
                        DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Tags saved for track \"{Path.GetFileName(track.Path)}\" from album \"{album.Title}\"", DownloadProgressChangedLevel.VerboseInfo));
                    }
                    catch (Exception ex)
                    {
                        _logger.Error(ex, "Unable to save tags for track \"{0}\" from album \"{1}\"", Path.GetFileName(track.Path), album.Title);
                        DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Unable to save tags for track \"{Path.GetFileName(track.Path)}\" from album \"{album.Title}\": {ex.Message}", DownloadProgressChangedLevel.Error));
                    }
                }

                // Note the file as downloaded
                currentFile.Downloaded = true;
                DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Downloaded track \"{Path.GetFileName(track.Path)}\" from album \"{album.Title}\"", DownloadProgressChangedLevel.IntermediateSuccess));
            }

            tries++;
            if (!trackDownloaded && tries < _userSettings.DownloadMaxTries)
            {
                await _resilienceService.WaitForCooldownAsync(tries, cancellationToken).ConfigureAwait(false);
            }
        } while (!trackDownloaded && tries < _userSettings.DownloadMaxTries);

        return trackDownloaded;
    }

    /// <summary>
    /// Downloads and returns the cover art of the specified album.
    /// Returns null if the cover art could not be downloaded in the max tries attempts.
    /// </summary>
    /// <param name="album">The album.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    private async Task<byte[]> DownloadCoverArtAsync(Album album, CancellationToken cancellationToken)
    {
        byte[] artwork = null;
        var tries = 0;
        var artworkDownloaded = false;

        TrackFile currentFile;
        try
        {
            currentFile = _downloadingFiles.First(f => f.Url == album.ArtworkUrl);
        }
        catch (Exception ex)
        {
            _logger.Error(ex);
            throw;
        }

        do
        {
            cancellationToken.ThrowIfCancellationRequested();

            var downloadService = new DownloadService();
            var artworkDownloadSucceeded = false;
            Exception artworkDownloadError = null;

            // Update progress bar when downloading
            downloadService.DownloadProgressChanged += (_, args) =>
            {
                currentFile.BytesReceived = args.ReceivedBytesSize;
            };

            // The Downloader library does not throw when a download fails or is cancelled:
            // it reports the outcome through the DownloadFileCompleted event instead.
            downloadService.DownloadFileCompleted += (_, args) =>
            {
                artworkDownloadError = args.Error;
                artworkDownloadSucceeded = args.Error == null && !args.Cancelled;
            };

            // Start download
            DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Downloading artwork from url: {album.ArtworkUrl}", DownloadProgressChangedLevel.VerboseInfo));

            try
            {
                await using var artworkStream = await downloadService.DownloadFileTaskAsync(album.ArtworkUrl, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested(); // See https://github.com/bezzad/Downloader/issues/203

                if (artworkDownloadSucceeded && artworkStream != null)
                {
                    artwork = await artworkStream.ToArrayAsync(cancellationToken).ConfigureAwait(false);
                    artworkDownloaded = true;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                artworkDownloadError = ex;
                artworkDownloadSucceeded = false;
            }

            if (artworkDownloaded)
            {
                currentFile.Downloaded = true;
                DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Downloaded artwork for album \"{album.Title}\"", DownloadProgressChangedLevel.IntermediateSuccess));
            }
            else
            {
                _logger.Error(artworkDownloadError, "Unable to download artwork for album \"{0}\"", album.Title);

                if (tries + 1 < _userSettings.DownloadMaxTries)
                {
                    DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Unable to download artwork for album \"{album.Title}\". Try {tries + 1} of {_userSettings.DownloadMaxTries}", DownloadProgressChangedLevel.Warning));
                }
                else
                {
                    DownloadProgressChanged?.Invoke(this, new DownloadProgressChangedArgs($"Unable to download artwork for album \"{album.Title}\". Hit max retries of {_userSettings.DownloadMaxTries}", DownloadProgressChangedLevel.Error));
                }
            }

            tries++;
            if (!artworkDownloaded && tries < _userSettings.DownloadMaxTries)
            {
                await _resilienceService.WaitForCooldownAsync(tries, cancellationToken).ConfigureAwait(false);
            }
        } while (!artworkDownloaded && tries < _userSettings.DownloadMaxTries);

        return artwork;
    }
}
