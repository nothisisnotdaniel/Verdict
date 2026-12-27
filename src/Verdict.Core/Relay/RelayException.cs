namespace Verdict.Core.Relay;

/// <summary>A relay call failed or the relay answered outside its schema. The message is a fixed text.</summary>
public sealed class RelayException : Exception
{
    public RelayException(string message)
        : base(message)
    {
    }

    public RelayException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
