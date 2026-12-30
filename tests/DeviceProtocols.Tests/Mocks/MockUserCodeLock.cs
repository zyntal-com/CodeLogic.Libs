using CL.DeviceProtocols.Protocols.ZWave.Cc;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Encapsulation;
using CL.DeviceProtocols.Protocols.ZWave.Cc.Specialized;
using CL.DeviceProtocols.Protocols.ZWave.Core;

namespace DeviceProtocols.Tests.Mocks;

/// <summary>A lock with User Code CC that remembers its codes (zwave-js <c>mockCCBehaviors/UserCode.ts</c>).</summary>
internal sealed class MockUserCodeLock
{
    private readonly Lock _lock = new();

    public MockUserCodeLock(MockNode node)
    {
        Node = node;
        node.Handler = Handle;
    }

    public MockNode Node { get; }
    public int MaxUsers { get; set; } = 10;
    public string AsciiChars { get; set; } = "0123456789";
    public bool AdminCodeSupported { get; set; }
    public bool AdminCodeDeactivation { get; set; }
    public bool BulkReports { get; set; }
    public string AdminCode { get; set; } = "";
    public List<UserIdStatus> Statuses { get; set; } = [UserIdStatus.Available, UserIdStatus.Enabled, UserIdStatus.Disabled];

    /// <summary>The codes in the lock.</summary>
    public Dictionary<int, (UserIdStatus Status, object Code)> Codes { get; } = [];

    /// <summary>Refuses every User Code Set (Supervision: Fail).</summary>
    public bool RefuseSets { get; set; }

    /// <summary>Answers instead of the lock; null leaves it to the lock, an empty list says nothing.</summary>
    public Func<CommandClass, IEnumerable<CommandClass>?>? Override { get; set; }

    private IEnumerable<CommandClass> Handle(CommandClass command)
    {
        lock (_lock)
        {
            Node.SupervisionAnswer = SupervisionStatus.Success;
            return Override?.Invoke(command) ?? Answer(command);
        }
    }

    private List<CommandClass> Answer(CommandClass command)
    {
        switch (command)
        {
            case UserCodeUsersNumberGet: return [new UserCodeUsersNumberReport(MaxUsers)];
            case UserCodeCapabilitiesGet:
                return [new UserCodeCapabilitiesReport
                {
                    SupportsAdminCode = AdminCodeSupported,
                    SupportsAdminCodeDeactivation = AdminCodeDeactivation,
                    SupportsMultipleUserCodeReport = BulkReports,
                    SupportedUserIdStatuses = Statuses,
                    SupportedKeypadModes = [KeypadMode.Normal],
                    SupportedAsciiChars = AsciiChars,
                }];
            case UserCodeGet g: return [g.UserId > MaxUsers ? new UserCodeReport(g.UserId, UserIdStatus.StatusNotAvailable) : Report(g.UserId)];
            case UserCodeExtendedUserCodeGet g:
                var ids = g.ReportMore ? Codes.Keys.Where(id => id >= g.UserId).Order().Take(2).ToList() : [g.UserId];
                if (ids.Count == 0) ids.Add(g.UserId);
                return [new UserCodeExtendedUserCodeReport([.. ids.Select(Entry)], Codes.Keys.Where(id => id > ids[^1]).Order().FirstOrDefault())];
            case UserCodeSet s: Set(s.UserId, s.UserIdStatus, s.UserCode); return [];
            case UserCodeExtendedUserCodeSet s:
                foreach (var c in s.UserCodes) Set(c.UserId, c.UserIdStatus, c.UserCode);
                return [];
            case UserCodeAdminCodeGet: return [new UserCodeAdminCodeReport(AdminCode)];
            case UserCodeAdminCodeSet s:
                if (AdminCodeSupported && (s.AdminCode.Length > 0 || AdminCodeDeactivation)) AdminCode = s.AdminCode;
                else Refuse();
                return [];
            default: return [];
        }
    }

    private void Refuse() => Node.SupervisionAnswer = SupervisionStatus.Fail;

    private UserCodeEntry Entry(int userId) =>
        Codes.TryGetValue(userId, out var c) ? new UserCodeEntry(userId, c.Status, c.Code) : new UserCodeEntry(userId, UserIdStatus.Available, "");

    private UserCodeReport Report(int userId) =>
        Codes.TryGetValue(userId, out var c) ? new UserCodeReport(userId, c.Status, c.Code) : new UserCodeReport(userId, UserIdStatus.Available, "");

    private void Set(int userId, UserIdStatus status, object? code)
    {
        if (RefuseSets || userId > MaxUsers) Refuse();
        else if (status == UserIdStatus.Available && userId == 0) Codes.Clear();
        else if (status == UserIdStatus.Available) Codes.Remove(userId);
        // The mock decodes what it gets as raw bytes for version 1.
        else Codes[userId] = (status, code is byte[] b ? UserCodes.Decode(b) : code!);
    }
}
