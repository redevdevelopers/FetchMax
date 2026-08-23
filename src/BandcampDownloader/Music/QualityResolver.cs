using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BandcampDownloader.Model;

namespace BandcampDownloader.Music;

internal interface IQualityResolver
{
    Task<AudioQuality> ResolveAsync(IMusicProvider provider, Album album, QualityPreference preference, CancellationToken cancellationToken);
}

internal sealed class QualityResolver : IQualityResolver
{
    // Ordered from best to worst.
    private static readonly AudioQuality[] QualityRanking =
    [
        AudioQuality.Flac,
        AudioQuality.Mp3_320,
        AudioQuality.Opus,
        AudioQuality.Aac,
        AudioQuality.Mp3_128,
    ];

    public async Task<AudioQuality> ResolveAsync(IMusicProvider provider, Album album, QualityPreference preference, CancellationToken cancellationToken)
    {
        var available = (await provider.GetAvailableQualitiesAsync(album, cancellationToken).ConfigureAwait(false)).ToHashSet();

        if (preference == QualityPreference.LosslessPreferred && available.Contains(AudioQuality.Flac))
        {
            return AudioQuality.Flac;
        }

        foreach (var quality in QualityRanking)
        {
            if (available.Contains(quality))
            {
                return quality;
            }
        }

        return AudioQuality.Mp3_128;
    }
}
