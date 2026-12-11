namespace Flooxfluid;

internal readonly record struct MediaCandidate<T>(T Session, string Source, bool Playing, bool WindowsCurrent, bool Previous);

internal sealed class MediaSelectionPolicy
{
    private readonly string mode, preferred;
    private readonly HashSet<string> appIds;
    public MediaSelectionPolicy(AppSettings settings)
    {
        mode = settings.MediaFilterMode;
        preferred = (settings.PreferredMediaApp ?? "").Trim();
        appIds = new HashSet<string>((settings.MediaFilterApps ?? []).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
    }

    internal IEnumerable<MediaCandidate<T>> Order<T>(IEnumerable<MediaCandidate<T>> candidates) =>
        candidates.Where(c => Allowed(c.Source))
            .OrderByDescending(c => c.Playing)
            .ThenByDescending(c => preferred.Length > 0 && string.Equals(preferred, c.Source.Trim(), StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(c => c.WindowsCurrent)
            .ThenByDescending(c => c.Previous)
            .ThenBy(c => c.Source, StringComparer.OrdinalIgnoreCase);

    private bool Allowed(string source) => mode switch
    {
        "Block list" => !appIds.Contains(source.Trim()),
        "Allow list" => appIds.Contains(source.Trim()),
        _ => true
    };
}
