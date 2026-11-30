using System;
using System.Reflection;

namespace Cts.Agent
{
    // The release (Directory.Build.props) and the commit it was built from:
    // `cts --version` says it, the agent's hello carries it, and the caches a
    // build writes are keyed by it.
    public static class BuildVersion
    {
        public static string Text()
        {
            var assembly = typeof(BuildVersion).Assembly;
            var info = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(assembly, typeof(AssemblyInformationalVersionAttribute));
            return Format(info?.InformationalVersion ?? assembly.GetName().Version.ToString(3));
        }

        // "4.0.0-beta.1+<sha>" is "4.0.0-beta.1 (commit <8 of sha>)": a pre-release keeps its suffix.
        internal static string Format(string informationalVersion)
        {
            var plus = informationalVersion.IndexOf('+');
            if (plus < 0) return informationalVersion;
            var commit = informationalVersion.Substring(plus + 1);
            var version = informationalVersion.Substring(0, plus);
            return commit.Length < 8 ? version : version + " (commit " + commit.Substring(0, 8) + ")";
        }
    }
}
