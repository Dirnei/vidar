namespace Vidar.Communication.Samsung;

// Curated fallback list of common Samsung TV apps (appId + display name). Used when the live
// ed.installedApp.get query fails or returns nothing, so the app dropdown is never empty on a
// reachable TV. App ids are the well-known Samsung Tizen ids; replace/extend from a real
// installed-app capture at live E2E.
public static class SamsungAppCatalog
{
    public static readonly IReadOnlyList<(string AppId, string Name)> Default = new (string, string)[]
    {
        ("3201907018807", "Netflix"),
        ("111299001912", "YouTube"),
        ("3201910019365", "Prime Video"),
        ("3201901017640", "Disney+"),
        ("3201606009684", "Spotify"),
        ("3201807016597", "Apple TV"),
        ("3201512006963", "Plex"),
    };
}
