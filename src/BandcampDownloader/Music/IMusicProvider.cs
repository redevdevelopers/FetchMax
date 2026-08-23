using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BandcampDownloader.Bandcamp.Download;
using BandcampDownloader.Model;

namespace BandcampDownloader.Music;

/// <summary>
/// A music source (e.g. Bandcamp) that can resolve URLs into albums and report
/// the audio qualities it can provide.
/// </summary>
internal interface IMusicProvider
{
    /// <summary>Unique identifier of the provider, e.g. "bandcamp".</summary>
    string Id { get; }

    /// <summary>Raised while resolving albums, so progress can be surfaced to the UI.</summary>
    event DownloadProgressChangedEventHandler DownloadProgressChanged;

    /// <summary>True if this provider can handle the specified URL.</summary>
    bool CanResolve(Uri url);

    /// <summary>Resolves the input (one or more URLs) into albums ready to download.</summary>
    Task<IReadOnlyCollection<Album>> ResolveAsync(string input, CancellationToken cancellationToken);

    /// <summary>Returns the audio qualities this provider can supply for the specified album.</summary>
    Task<IReadOnlyCollection<AudioQuality>> GetAvailableQualitiesAsync(Album album, CancellationToken cancellationToken);
}
