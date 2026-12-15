namespace Vidar.Communication.CalDav;

/// <summary>One CalDAV account: where it is and how to sign in.</summary>
public sealed record CalDavAccount(Uri Server, string User, string Password)
{
    /// <summary>How the account is named to the user.</summary>
    public string Label => $"{User} at {Server.Host}";

    // A record prints all its members; the password must never reach a log.
    public override string ToString() => Label;
}

/// <summary>A calendar collection of the account. <paramref name="Url"/> is absolute and is the
/// device's native id; <paramref name="Color"/> is <c>#RRGGBB</c> or null.</summary>
public sealed record CalDavCalendar(string Url, string Name, string? Color, string? CTag);

public enum CalDavError
{
    /// <summary>The server refused the credentials.</summary>
    Rejected,
    /// <summary>No answer, or the server is failing.</summary>
    Unreachable,
    /// <summary>The address answers but leads to no calendar.</summary>
    NoCalendars,
    /// <summary>Any other answer that is not the expected one.</summary>
    Failed,
    /// <summary>A write found another version on the server than the one it meant to replace.</summary>
    Conflict,
}

public sealed class CalDavException(CalDavError error, string message) : Exception(message)
{
    public CalDavError Error { get; } = error;

    /// <summary>The HTTP status the server answered with, when the failure is an answer.</summary>
    public int? Status { get; init; }
}

/// <summary>One event resource of a calendar: where it is, its version and its iCalendar text.</summary>
public sealed record CalDavResource(string Url, string? ETag, string Data);

/// <summary>
/// One occurrence of an event. A timed event is the instants <paramref name="Start"/> to
/// <paramref name="End"/>. An all-day event is the dates <paramref name="StartDate"/> to
/// <paramref name="EndDate"/> (exclusive) and has no time zone; its Start and End are those dates'
/// midnights in the worker's zone, only so that both kinds can be compared and ordered.
/// </summary>
public sealed record CalendarOccurrence(
    string Id,
    string Title,
    DateTimeOffset Start,
    DateTimeOffset End,
    bool AllDay,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string? Location,
    string? Description = null,
    // Part of an event that repeats: changing it here would change every repetition.
    bool Recurring = false)
{
    /// <summary>Whether the occurrence touches [from, to). An event without a length counts at its start.</summary>
    public bool Overlaps(DateTimeOffset from, DateTimeOffset to) =>
        Start < to && (End > from || (End == Start && Start >= from));
}
