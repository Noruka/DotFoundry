using Microsoft.Extensions.Logging;
using DotFoundry.Data;
using DotFoundry.Extensions;
using DotFoundry.Runtime.Environments;
using DotFoundry.Security;
using DotFoundry.Tables;
using static DotFoundry.Globalization.Translations;

namespace DotFoundry.Runtime.Debugging;

/// <summary>Error codes of active sessions (range <c>DF0660</c>–<c>DF0669</c>).</summary>
public static class SessionErrors
{
    /// <summary>The session was closed while it was working; what it had not committed was not saved.</summary>
    public const string Closed = ClosedSessionInterceptor.SessionClosed;

    /// <summary>Someone tried to close the session they are using.</summary>
    public const string OwnSession = "DF0661";
}

/// <summary>
/// Closes sessions of the current environment for the acting user, who needs the Delete permission on
/// <see cref="ActiveSession"/>. Closing cancels what the session is running; it neither signs the user out nor blocks them.
/// </summary>
public sealed class SessionControl(EnvironmentAccessor environment, SessionRegistry registry, ExecutionOrigin origin, ICurrentUser user, IPermissions permissions, ILogger<SessionControl> logger)
{
    /// <summary>Closes the given sessions; returns how many were still open.</summary>
    public int Close(IReadOnlyCollection<string> sessionIds)
    {
        permissions.Require(typeof(ActiveSession), TablePermission.Delete);
        if (sessionIds.Contains(origin.SessionId))
            throw new PlatformException(T("You cannot close the session you are using. ({0})", SessionErrors.OwnSession));
        return Close(registry.Of(environment.Current).Where(s => sessionIds.Contains(s.SessionId)));
    }

    /// <summary>Closes every session of a user or API client in this environment, except the one being used; returns how many.</summary>
    public int CloseAllOf(Guid userId)
    {
        permissions.Require(typeof(ActiveSession), TablePermission.Delete);
        return userId == Guid.Empty ? 0 : Close(registry.Of(environment.Current).Where(s => s.UserId == userId && s.SessionId != origin.SessionId));
    }

    private int Close(IEnumerable<SessionInfo> sessions)
    {
        var closed = 0;
        foreach (var session in sessions)
        {
            if (!session.Close(user.DisplayName)) continue;
            closed++;
            logger.LogWarning("{User} closed the {Kind} session {Session} of {SessionUser} in {Environment} ({Description}).",
                user.DisplayName, session.Kind, session.SessionId, session.UserName, session.Environment.Name, session.Description);
        }
        return closed;
    }
}
