namespace Verdict.Requests;

/// <summary>Whether the app reaches its relay (<see cref="RequestService.RelayState"/>).</summary>
public enum RelayState
{
    /// <summary>No relay URL in the settings.</summary>
    NotSet,

    /// <summary>A relay URL, but no poll has finished since start or since the URL changed.</summary>
    Checking,

    /// <summary>The last poll reached the relay.</summary>
    Connected,

    /// <summary>The last poll did not reach the relay; polling goes on.</summary>
    Offline,
}
