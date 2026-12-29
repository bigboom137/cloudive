using System.ComponentModel;
using System.Diagnostics;
using Cloudive.Native;

namespace Cloudive.Link;

internal sealed partial class PhoneLink
{
    /// <summary>For a little longer than until it's called again.</summary>
    private static partial void StayAwake()
    {
        var info = Programs.Prepare("systemd-inhibit", "--what=idle:sleep", "--mode=block", "--who=Cloudive", "--why=A phone is using Claude Code", "sleep", "40");
        try { using var _ = Process.Start(info); }
        catch (Win32Exception) { }
    }
}
