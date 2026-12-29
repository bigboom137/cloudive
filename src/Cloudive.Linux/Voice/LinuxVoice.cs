using System.ComponentModel;
using System.Diagnostics;
using Cloudive.Native;

namespace Cloudive.Voice;

/// <summary>Talks with the voice that screen readers use here, which the person can change in Speech Dispatcher's settings. It's made on this PC, so nothing is sent anywhere.</summary>
internal sealed class LinuxVoice : IVoice
{
    private const string Program = "spd-say";

    public async Task SayAsync(IReadOnlyList<string> pieces, CancellationToken ct)
    {
        foreach (var piece in pieces)
        {
            ct.ThrowIfCancellationRequested();
            Process process;
            try { process = Process.Start(Programs.Prepare(Program, "--wait", "--application-name=Cloudive", $"--language={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}", "--", piece))!; }
            catch (Win32Exception e) { throw new VoiceException("This PC has no voice to read with. Install the package speech-dispatcher.", e); }
            using (process)
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                try { await process.WaitForExitAsync(ct); }
                catch (OperationCanceledException)
                {
                    process.Kill();
                    // It would otherwise finish the piece without us.
                    await Programs.AskAsync(Program, "--cancel");
                    throw;
                }
                if (process.ExitCode != 0) throw new VoiceException("Couldn't read that out loud. Check that speakers or headphones are connected.");
            }
        }
    }
}
