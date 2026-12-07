// An application named on the command line (cts build --app, cts test --app):
// by its own name, or with its device before it ("Device_1/Application") as
// cts project list-devices and the refusals name it, which tells apart two
// devices that each have an application of one name.
using System;

namespace Cts.Agent
{
    internal static class ApplicationName
    {
        // The application as the user is shown it: its device's path, then its name.
        public static string Of(string devicePath, string application) => devicePath + "/" + application;

        // Whether *asked* names the application: its name, or the end of its
        // device's path then its name, whatever the casing.
        public static bool Names(string asked, string devicePath, string application)
        {
            var wanted = (asked ?? "").Trim().Trim('/');
            var full = Of(devicePath, application);
            return wanted.Length > 0 && (string.Equals(full, wanted, StringComparison.OrdinalIgnoreCase)
                || full.EndsWith("/" + wanted, StringComparison.OrdinalIgnoreCase));
        }
    }
}
