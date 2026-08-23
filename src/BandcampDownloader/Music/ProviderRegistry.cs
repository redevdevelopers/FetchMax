using System;
using System.Collections.Generic;
using System.Linq;

namespace BandcampDownloader.Music;

internal interface IProviderRegistry
{
    IReadOnlyCollection<IMusicProvider> All { get; }

    IMusicProvider ResolveProvider(Uri url);
}

internal sealed class ProviderRegistry : IProviderRegistry
{
    private readonly IReadOnlyList<IMusicProvider> _providers;

    public ProviderRegistry(IEnumerable<IMusicProvider> providers)
    {
        _providers = providers.ToList();
    }

    public IReadOnlyCollection<IMusicProvider> All => _providers;

    public IMusicProvider ResolveProvider(Uri url)
    {
        return _providers.FirstOrDefault(p => p.CanResolve(url)) ?? _providers.First();
    }
}
