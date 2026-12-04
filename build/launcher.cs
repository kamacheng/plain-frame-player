using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("Plain Frame")]
[assembly: AssemblyDescription("Plain Frame Launcher")]
[assembly: AssemblyProduct("Plain Frame")]
[assembly: AssemblyCompany("Plain Frame")]

internal static class Launcher
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetCommandLineW();

    [STAThread]
    private static int Main()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        string targetExe = Path.Combine(baseDir, "app", "PlainFrame.exe");
        if (!File.Exists(targetExe)) return 1;

        string rawArgs = ExtractRawArgs(Marshal.PtrToStringUni(GetCommandLineW()) ?? "");
        var psi = new ProcessStartInfo
        {
            FileName = targetExe,
            Arguments = rawArgs,
            UseShellExecute = false
        };

        try
        {
            Process.Start(psi);
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    private static string ExtractRawArgs(string cmdLine)
    {
        int i = 0;
        int n = cmdLine.Length;
        while (i < n && char.IsWhiteSpace(cmdLine[i])) i++;
        if (i >= n) return "";

        if (cmdLine[i] == '"')
        {
            i++;
            while (i < n && cmdLine[i] != '"') i++;
            if (i < n) i++;
        }
        else
        {
            while (i < n && !char.IsWhiteSpace(cmdLine[i])) i++;
        }

        while (i < n && char.IsWhiteSpace(cmdLine[i])) i++;
        return i < n ? cmdLine.Substring(i) : "";
    }
}
