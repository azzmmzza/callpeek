namespace CallPeek.Core;

public enum WatcherState
{
    Stopped,
    Registering,
    Registered,
    RegistrationFailed,
}

/// <summary>An inbound call the PBX is offering us. We display it; we never answer it.</summary>
public sealed class IncomingCall
{
    /// <summary>Display name from the From header — the PBX's known_callers/employees label, when set.</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>User part of the From URI — the caller's number.</summary>
    public string Number { get; init; } = "";

    /// <summary>SIP Call-ID, used to correlate CANCEL/BYE with this call.</summary>
    public string CallId { get; init; } = "";

    public DateTimeOffset ArrivedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>What to actually show: "Name (number)", or whichever half we have.</summary>
    public string Label
    {
        get
        {
            var name = DisplayName.Trim().Trim('"');
            var num = Number.Trim();

            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(num) && name != num)
                return $"{name} ({num})";
            if (!string.IsNullOrEmpty(name)) return name;
            if (!string.IsNullOrEmpty(num)) return num;
            return "Unknown caller";
        }
    }

    public override string ToString() => Label;
}

public sealed class CallStartedEventArgs(IncomingCall call) : EventArgs
{
    public IncomingCall Call { get; } = call;
}

public sealed class CallEndedEventArgs(string callId, string reason) : EventArgs
{
    public string CallId { get; } = callId;
    public string Reason { get; } = reason;
}

public sealed class StateChangedEventArgs(WatcherState state, string? detail) : EventArgs
{
    public WatcherState State { get; } = state;
    public string? Detail { get; } = detail;
}
