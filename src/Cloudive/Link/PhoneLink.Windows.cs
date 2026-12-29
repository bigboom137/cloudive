using Cloudive.Native;

namespace Cloudive.Link;

internal sealed partial class PhoneLink
{
    private static partial void StayAwake() => Win32.SetThreadExecutionState(Win32.ES_SYSTEM_REQUIRED);
}
