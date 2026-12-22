#region copyright
//  Copyright (C) 2022 Auto Dark Mode
//
//  This program is free software: you can redistribute it and/or modify
//  it under the terms of the GNU General Public License as published by
//  the Free Software Foundation, version 3 of the License, or
//  (at your option) any later version.
//
//  This program is distributed in the hope that it will be useful,
//  but WITHOUT ANY WARRANTY; without even the implied warranty of
//  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
//  GNU General Public License for more details.
//
//  You should have received a copy of the GNU General Public License
//  along with this program.  If not, see <https://www.gnu.org/licenses/>.
#endregion
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using AutoDarkModeLib;
using AutoDarkModeSvc.Communication;

namespace AutoDarkModeSvc.Handlers;

/// <summary>
/// Hands a High Contrast scheme apply to the App process. Applying an HC theme shows the system
/// "Please Wait" screen, and that screen is drawn inside the process that calls IThemeManager2: measured
/// on Win11 26H2, the service host shows it for every apply, while the App host is largely silent
/// (~1 out of 10 applies, and none with the App window minimized). So the service asks the App to apply
/// the scheme when the App is resident, and applies it itself as a fallback. The App is asked on the
/// reverse command channel (Address.PipeAppRequest), and the result is verified in the registry, so a
/// missing App, a dead listener, or a failed apply all fall back to the direct apply.
/// High Contrast is never enabled or disabled through this handler - the App side re-checks the registry
/// and refuses to apply when High Contrast is off.
/// </summary>
internal static class AppDelegationHandler
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    /// <summary>
    /// Asks the running App to apply the scheme and verifies the result in the registry.
    /// </summary>
    /// <param name="target">canonical scheme the App should apply</param>
    /// <param name="connectTimeoutMs">how long to wait for the App's pipe to accept the connection</param>
    /// <param name="responseTimeoutMs">how long to wait for the App's answer</param>
    /// <returns>true if the target scheme is active in the registry after the App answered; false if the
    /// App is not running, did not answer, answered with a failure, or the registry does not show the target</returns>
    public static bool TryApplyScheme(HcScheme target, int connectTimeoutMs = 500, int responseTimeoutMs = 60000)
    {
        int session = Process.GetCurrentProcess().SessionId;
        Process[] app = Process.GetProcessesByName("AutoDarkModeApp");
        bool running = app.Any(p => p.SessionId == session);
        foreach (Process p in app) p.Dispose();
        if (!running)
        {
            Logger.Debug("no Auto Dark Mode App is running in this session, scheme switch cannot be delegated");
            return false;
        }

        string reply;
        try
        {
            using NamedPipeClientStream client = new(".", Address.PipePrefix + Address.PipeAppRequest, PipeDirection.InOut,
                PipeOptions.Asynchronous);
            client.Connect(connectTimeoutMs);
            StreamWriter sw = new(client) { AutoFlush = true };
            sw.WriteLine($"{Command.ApplyHcScheme} {target}");
            StreamReader sr = new(client);
            // .NET (Core) PipeStreams do not support ReadTimeout, so the answer is awaited with a
            // cancellation token instead
            using var cts = new CancellationTokenSource(responseTimeoutMs);
            reply = sr.ReadLineAsync(cts.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Logger.Debug(ex, $"App did not answer the High Contrast scheme request ({target}):");
            return false;
        }

        if (reply?.Trim() != "ok")
        {
            Logger.Debug($"App answered '{reply}' to the High Contrast scheme request ({target})");
            return false;
        }

        // themeui writes the High Contrast registry values synchronously during the apply, so a re-read is the verification
        HcScheme? active = RegistryHandler.GetCurrentHighContrastScheme();
        if (!(RegistryHandler.IsHighContrastEnabled() && active == target))
        {
            Logger.Debug($"App reported the scheme as applied, the registry reports {(active is null ? "no scheme" : HighContrastHelper.GetEnglishName(active.Value))}");
            return false;
        }
        Logger.Info($"High Contrast scheme request ({target}) was executed by the App process");
        return true;
    }
}
