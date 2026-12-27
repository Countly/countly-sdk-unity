public interface ISessionModule
{
    /// <summary>
    /// Begins a session. Works only with "EnableManualSessionControl", and is ignored while a session runs.
    /// </summary>
    void BeginSession();

    /// <summary>
    /// Reports the time that passed in the running session. Call it regularly, for example once per minute, as the server only
    /// knows the time that was reported. Works only with "EnableManualSessionControl". With
    /// "EnableManualSessionControlHybridMode" the SDK does this by itself, and the call is ignored.
    /// </summary>
    void UpdateSession();

    /// <summary>
    /// Ends the running session. Works only with "EnableManualSessionControl".
    /// </summary>
    void EndSession();
}
