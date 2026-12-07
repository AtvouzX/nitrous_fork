using System;
using System.Collections.Generic;
using System.Windows;

namespace Nitrous.Ui.Styles;

/// <summary>
/// Thread-local caching <see cref="ResourceDictionary"/> that parses shared XAML dictionaries
/// at most once per UI thread while remaining safe for isolated STA unit tests.
/// </summary>
public class SharedResourceDictionary : ResourceDictionary
{
    private static readonly Uri CanonicalDashboardStylesUri = new(
        "pack://application:,,,/Nitrous;component/Ui/Styles/DashboardStyles.xaml",
        UriKind.Absolute);

    [ThreadStatic]
    private static Dictionary<Uri, ResourceDictionary>? _cache;

    [ThreadStatic]
    private static int _cacheHits;

    [ThreadStatic]
    private static int _cacheMisses;

    internal static int CacheHitsForTesting => _cacheHits;
    internal static int CacheMissesForTesting => _cacheMisses;

    internal static void ClearThreadCacheForTesting()
    {
        _cache?.Clear();
        _cacheHits = 0;
        _cacheMisses = 0;
    }

    private Uri? _sourceUri;

    public new Uri? Source
    {
        get => _sourceUri;
        set
        {
            if (value == null)
            {
                _sourceUri = null;
                MergedDictionaries.Clear();
                return;
            }

            Uri resolved = ResolveCanonicalUri(value);
            if (Equals(_sourceUri, resolved) && MergedDictionaries.Count > 0)
            {
                return;
            }

            _sourceUri = resolved;
            MergedDictionaries.Clear();

            var cache = _cache ??= new Dictionary<Uri, ResourceDictionary>();
            if (cache.TryGetValue(resolved, out var cached))
            {
                _cacheHits++;
                MergedDictionaries.Add(cached);
                return;
            }

            _cacheMisses++;
            var loaded = new ResourceDictionary { Source = resolved };
            cache[resolved] = loaded;
            MergedDictionaries.Add(loaded);
        }
    }

    private static Uri ResolveCanonicalUri(Uri value)
    {
        if (value.IsAbsoluteUri) return value;

        string text = value.OriginalString;
        if (text.EndsWith("DashboardStyles.xaml", StringComparison.OrdinalIgnoreCase))
        {
            return CanonicalDashboardStylesUri;
        }

        return new Uri($"pack://application:,,,/Nitrous;component/Ui/Styles/{text.TrimStart('/', '.')}", UriKind.Absolute);
    }
}
