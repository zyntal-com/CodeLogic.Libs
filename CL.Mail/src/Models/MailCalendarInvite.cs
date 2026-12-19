using System.Globalization;
using System.Text;
using CodeLogic.Core.Results;

namespace CL.Mail.Models;

/// <summary>What a calendar message asks of its recipient (RFC 5546).</summary>
public enum MailCalendarMethod
{
    /// <summary>Information only.</summary>
    Publish,
    /// <summary>An invitation or an update to one.</summary>
    Request,
    /// <summary>An attendee's answer.</summary>
    Reply,
    /// <summary>The event is cancelled.</summary>
    Cancel
}

/// <summary>A person invited to an event.</summary>
/// <param name="Address">E-mail address.</param>
/// <param name="Name">Display name.</param>
/// <param name="Status">Participation status such as <c>NEEDS-ACTION</c>, <c>ACCEPTED</c> or <c>DECLINED</c>.</param>
public sealed record MailCalendarAttendee(string Address, string? Name = null, string? Status = null);

/// <summary>One calendar event (an iCalendar <c>VEVENT</c>, RFC 5545). Recurrence rules are not modelled.</summary>
public sealed record MailCalendarInvite
{
    /// <summary>Identifier shared by an invitation, its updates, answers and cancellation.</summary>
    public required string Uid { get; init; }

    /// <summary>Title.</summary>
    public required string Summary { get; init; }

    /// <summary>Start time. For an all-day event only the date is used.</summary>
    public required DateTimeOffset Start { get; init; }

    /// <summary>End time, after <see cref="Start"/>. For an all-day event the first day that is not part of it.</summary>
    public required DateTimeOffset End { get; init; }

    /// <summary>True for a date-only event.</summary>
    public bool IsAllDay { get; init; }

    /// <summary>Longer text.</summary>
    public string? Description { get; init; }

    /// <summary>Place or meeting link.</summary>
    public string? Location { get; init; }

    /// <summary>Who invites.</summary>
    public MailContact? Organizer { get; init; }

    /// <summary>Who is invited.</summary>
    public IReadOnlyList<MailCalendarAttendee> Attendees { get; init => field = value ?? []; } = [];

    /// <summary>Revision number; raise it for each update of the same <see cref="Uid"/>.</summary>
    public int Sequence { get; init; }

    /// <summary>What the message asks of its recipient.</summary>
    public MailCalendarMethod Method { get; init; } = MailCalendarMethod.Request;

    /// <summary>Returns why this invitation cannot be sent, or <c>null</c>.</summary>
    internal string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Uid) || Uid.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0) return "The invitation needs a single-line Uid";
        if (string.IsNullOrWhiteSpace(Summary)) return "The invitation needs a Summary";
        if (End <= Start) return "The invitation's End must be after its Start";
        if (Sequence < 0) return "The invitation's Sequence cannot be negative";
        if (!Enum.IsDefined(Method)) return "The invitation's Method is not known";
        var people = Attendees.Select(a => (a.Address, a.Name, a.Status))
            .Concat(Organizer is null ? [] : [(Organizer.Address, Organizer.Name, (string?)null)]);
        foreach (var (address, name, status) in people)
            if (!IsBareAddress(address) || HasControl(name) || HasControl(status))
                return $"The invitation has a malformed participant: '{address}'";
        return null;

        static bool HasControl(string? value) => value is not null && value.Any(char.IsControl);

        // Only the address itself: comments and display names would be written into the line as they are.
        static bool IsBareAddress(string address) => Services.SmtpService.IsValidAddress(address)
            && !address.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c is '(' or ')' or '<' or '>' or ',' or ';' or '"');
    }

    /// <summary>Writes the event as an iCalendar object with times in UTC.</summary>
    public string ToICalendar()
    {
        var text = new StringBuilder();
        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//CodeLogic//CL.Mail//EN");
        Line($"METHOD:{Method.ToString().ToUpperInvariant()}");
        Line("BEGIN:VEVENT");
        Line($"UID:{Escape(Uid)}");
        Line($"DTSTAMP:{Utc(DateTimeOffset.UtcNow)}");
        if (IsAllDay)
        {
            Line($"DTSTART;VALUE=DATE:{Start.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}");
            Line($"DTEND;VALUE=DATE:{End.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}");
        }
        else
        {
            Line($"DTSTART:{Utc(Start)}");
            Line($"DTEND:{Utc(End)}");
        }
        Line($"SEQUENCE:{Sequence.ToString(CultureInfo.InvariantCulture)}");
        Line($"SUMMARY:{Escape(Summary)}");
        if (!string.IsNullOrEmpty(Description)) Line($"DESCRIPTION:{Escape(Description)}");
        if (!string.IsNullOrEmpty(Location)) Line($"LOCATION:{Escape(Location)}");
        if (Method == MailCalendarMethod.Cancel) Line("STATUS:CANCELLED");
        if (Organizer is not null) Line($"ORGANIZER{Name(Organizer.Name)}:mailto:{Clean(Organizer.Address)}");
        foreach (var attendee in Attendees)
        {
            var status = attendee.Status ?? "NEEDS-ACTION";
            var rsvp = Method == MailCalendarMethod.Request ? ";RSVP=TRUE" : "";
            Line($"ATTENDEE{Name(attendee.Name)};PARTSTAT={Parameter(Clean(status))}{rsvp}:mailto:{Clean(attendee.Address)}");
        }
        Line("END:VEVENT");
        Line("END:VCALENDAR");
        return text.ToString();

        static string Utc(DateTimeOffset value) => value.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        static string Escape(string value) => value.ReplaceLineEndings("\n").Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\n", "\\n");
        static string Parameter(string value) => value.Replace("\"", "'").IndexOfAny([':', ';', ',']) >= 0 ? $"\"{value.Replace("\"", "'")}\"" : value.Replace("\"", "'");
        static string Name(string? name) => string.IsNullOrWhiteSpace(name) ? "" : $";CN=\"{Clean(name).Replace("\"", "'")}\"";
        // Nothing may start a new content line, also when the event was never validated.
        static string Clean(string value) => string.Concat(value.Where(c => !char.IsControl(c) && c is not '\u2028' and not '\u2029'));

        // Content lines are folded at 75 octets, never inside a character.
        void Line(string line)
        {
            var octets = 0;
            foreach (var rune in line.EnumerateRunes())
            {
                if (octets + rune.Utf8SequenceLength > 75)
                {
                    text.Append("\r\n ");
                    octets = 1;
                }
                text.Append(rune.ToString());
                octets += rune.Utf8SequenceLength;
            }
            text.Append("\r\n");
        }
    }

    /// <summary>
    /// Reads the first event of an iCalendar object, such as the content of a <c>text/calendar</c> part. A time without a
    /// zone, or with a zone this system does not know, is read as UTC.
    /// </summary>
    public static Result<MailCalendarInvite> Parse(string iCalendar)
    {
        ArgumentNullException.ThrowIfNull(iCalendar);
        var lines = iCalendar.ReplaceLineEndings("\n").Replace("\n ", "").Replace("\n\t", "").Split('\n');

        var method = MailCalendarMethod.Publish;
        string? uid = null, summary = null, description = null, location = null;
        DateTimeOffset? start = null, end = null;
        TimeSpan? duration = null;
        var allDay = false;
        var sequence = 0;
        MailContact? organizer = null;
        var attendees = new List<MailCalendarAttendee>();
        var path = new Stack<string>();
        var seenEvent = false;

        try
        {
            foreach (var line in lines)
            {
                var (name, parameters, value) = Split(line);
                if (name == "BEGIN") { path.Push(value.ToUpperInvariant()); continue; }
                if (name == "END")
                {
                    if (path.Count > 0 && path.Pop() == "VEVENT") { seenEvent = true; break; }
                    continue;
                }
                if (name == "METHOD" && path.Count == 1 && Enum.TryParse(value, true, out MailCalendarMethod parsed)) method = parsed;
                if (path.Count == 0 || path.Peek() != "VEVENT") continue;   // skips VTIMEZONE and VALARM

                switch (name)
                {
                    case "UID": uid = Unescape(value); break;
                    case "SUMMARY": summary = Unescape(value); break;
                    case "DESCRIPTION": description = Unescape(value); break;
                    case "LOCATION": location = Unescape(value); break;
                    case "SEQUENCE": sequence = int.Parse(value, CultureInfo.InvariantCulture); break;
                    case "DTSTART": start = Time(value, parameters, out allDay); break;
                    case "DTEND": end = Time(value, parameters, out _); break;
                    case "DURATION": duration = Duration(value); break;
                    case "ORGANIZER": organizer = new MailContact(Address(value), parameters.GetValueOrDefault("CN")); break;
                    case "ATTENDEE":
                        attendees.Add(new(Address(value), parameters.GetValueOrDefault("CN"), parameters.GetValueOrDefault("PARTSTAT")));
                        break;
                }
            }

            if (!seenEvent || uid is null || start is null)
                return MailErrors.Validation(MailErrorCodes.InvalidCalendar, "The calendar data has no complete event");

            return new MailCalendarInvite
            {
                Uid = uid,
                Summary = summary ?? "",
                Start = start.Value,
                End = end ?? start.Value + (duration ?? (allDay ? TimeSpan.FromDays(1) : TimeSpan.Zero)),
                IsAllDay = allDay,
                Description = description,
                Location = location,
                Organizer = organizer,
                Attendees = attendees.AsReadOnly(),
                Sequence = sequence,
                Method = method
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException)
        {
            return MailErrors.Validation(MailErrorCodes.InvalidCalendar, "The calendar data is malformed");
        }

        static (string Name, Dictionary<string, string> Parameters, string Value) Split(string line)
        {
            var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var quoted = false;
            var parts = new List<string>();
            var from = 0;
            for (var i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') quoted = !quoted;
                else if (!quoted && line[i] is ';' or ':')
                {
                    parts.Add(line[from..i]);
                    from = i + 1;
                    if (line[i] == ':')
                    {
                        foreach (var part in parts.Skip(1))
                            if (part.IndexOf('=') is var equals and > 0)
                                parameters[part[..equals]] = part[(equals + 1)..].Trim('"');
                        return (parts[0].ToUpperInvariant(), parameters, line[from..]);
                    }
                }
            }
            return ("", parameters, "");
        }

        static string Unescape(string value)
        {
            var text = new StringBuilder(value.Length);
            for (var i = 0; i < value.Length; i++)
            {
                if (value[i] == '\\' && i + 1 < value.Length)
                {
                    var next = value[++i];
                    text.Append(next is 'n' or 'N' ? '\n' : next);
                }
                else text.Append(value[i]);
            }
            return text.ToString();
        }

        static string Address(string value) =>
            value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? value[7..] : value;

        static DateTimeOffset Time(string value, Dictionary<string, string> parameters, out bool dateOnly)
        {
            dateOnly = value.Length == 8;
            if (dateOnly)
                return new DateTimeOffset(DateTime.ParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture), TimeSpan.Zero);
            var utc = value.EndsWith('Z');
            var local = DateTime.ParseExact(value.TrimEnd('Z'), "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
            if (!utc && parameters.TryGetValue("TZID", out var id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
                return new DateTimeOffset(local, zone.GetUtcOffset(local));
            return new DateTimeOffset(local, TimeSpan.Zero);
        }

        static TimeSpan Duration(string value) =>
            value.EndsWith('W')
                ? TimeSpan.FromDays(7 * int.Parse(value.AsSpan().TrimStart("+P").TrimEnd('W'), CultureInfo.InvariantCulture))
                : System.Xml.XmlConvert.ToTimeSpan(value.TrimStart('+'));
    }
}
