namespace BandcampDownloader.Music;

/// <summary>
/// How the app should pick the audio quality for a download.
/// </summary>
public enum QualityPreference
{
    /// <summary>The highest quality the provider offers.</summary>
    HighestAvailable,

    /// <summary>Lossless (FLAC) when available, otherwise the highest lossy quality.</summary>
    LosslessPreferred,
}
