using System.Security.AccessControl;
using System.Security.Principal;

namespace UltraChill.Core.Security;

/// <summary>
/// Cross-session global mutex used exclusively by the headless '--host-agent' process
/// so both Windows Service (Session 0 SYSTEM) and UI MainWindow (Session 1 Admin/User)
/// can reliably detect whether the background host agent is active.
/// </summary>
public static class HostAgentMutex
{
    public const string MutexName = @"Global\UltraChill_HostAgent_Active";

    public static Mutex? Acquire()
    {
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            MutexRights.FullControl,
            AccessControlType.Allow));

        var mutex = MutexAcl.Create(true, MutexName, out bool createdNew, security);
        if (!createdNew)
        {
            // Another --host-agent instance already holds it
            try
            {
                if (!mutex.WaitOne(0))
                {
                    mutex.Dispose();
                    return null;
                }
            }
            catch (AbandonedMutexException)
            {
                // Previous --host-agent crashed; we now own the mutex
            }
        }
        return mutex;
    }

    public static bool IsAgentActive()
    {
        try
        {
            if (Mutex.TryOpenExisting(MutexName, out Mutex? existing))
            {
                existing.Dispose();
                return true;
            }
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // Exists in another privilege context -> active
            return true;
        }
        catch
        {
            return false;
        }
    }
}
