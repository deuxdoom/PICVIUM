using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Picvium.App.Tests.Platform;

/// <summary>A private application hive file (RegLoadAppKey): tests never read or write the user's registry.</summary>
[SupportedOSPlatform("windows")]
internal sealed class PrivateRegistryHive : IDisposable
{
    public RegistryKey Root { get; }

    public PrivateRegistryHive(string file)
    {
        const int AllAccess = 0xF003F;
        var error = RegLoadAppKey(file, out var handle, AllAccess, 0, 0);
        if (error != 0) throw new Win32Exception(error);
        Root = RegistryKey.FromHandle(handle);
    }

    public void Dispose() => Root.Dispose();

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegLoadAppKeyW")]
    private static extern int RegLoadAppKey(string file, out SafeRegistryHandle key, int sam, int options, int reserved);
}
