using System;
using System.Runtime.InteropServices;
using System.Text;
using QuickWheel.Models;

namespace QuickWheel.Native;

internal static class ShellNative
{
    public static readonly Guid IidShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    public static readonly Guid IidPropertyStore = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    public static readonly PropertyKey PkeyAppUserModelId = new()
    {
        FormatId = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
        PropertyId = 5,
    };

    public const uint SIIGBF_BIGGERSIZEOK = 0x00000001;
    public const uint SIIGBF_ICONONLY = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    public struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PropVariant
    {
        public ushort VarType;
        public ushort Reserved1;
        public ushort Reserved2;
        public ushort Reserved3;
        public IntPtr Pointer;
        public IntPtr Pointer2;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeMethods.NativeSize size, uint flags, out IntPtr phbm);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint propertyCount);
        [PreserveSig] int GetAt(uint propertyIndex, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [Guid("0000010b-0000-0000-c000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHGetPropertyStoreFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        uint flags,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? ppv);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHGetPropertyStoreForWindow(
        IntPtr hwnd,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? ppv);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    public static IntPtr? GetShellIconBitmap(string parsingName, int size, out int hresult)
    {
        hresult = -1;
        var iid = IidShellItemImageFactory;
        hresult = SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out var factory);
        if (hresult != 0 || factory is null)
            return null;
        try
        {
            var requested = new NativeMethods.NativeSize { Width = size, Height = size };
            var hr = factory.GetImage(requested, SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out var bitmap);
            if (hr != 0 || bitmap == IntPtr.Zero)
            {
                hresult = hr;
                return null;
            }
            hresult = 0;
            return bitmap;
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    public static string? ReadWindowAppUserModelId(IntPtr hwnd)
    {
        IPropertyStore? store = null;
        try
        {
            var iid = IidPropertyStore;
            if (SHGetPropertyStoreForWindow(hwnd, ref iid, out store) != 0 || store is null)
                return null;
            return ReadStoreString(store, PkeyAppUserModelId);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (store is not null)
                Marshal.ReleaseComObject(store);
        }
    }

    public static string? ReadStoreAppUserModelId(string parsingName)
    {
        IPropertyStore? store = null;
        try
        {
            var iid = IidPropertyStore;
            if (SHGetPropertyStoreFromParsingName(parsingName, IntPtr.Zero, 0, ref iid, out store) != 0 || store is null)
                return null;
            return ReadStoreString(store, PkeyAppUserModelId);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (store is not null)
                Marshal.ReleaseComObject(store);
        }
    }

    private static string? ReadStoreString(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(ref key, out var value) != 0)
            return null;
        try
        {
            const ushort vtLpwstr = 31;
            if (value.VarType == vtLpwstr && value.Pointer != IntPtr.Zero)
                return Marshal.PtrToStringUni(value.Pointer);
            return null;
        }
        finally
        {
            PropVariantClear(ref value);
        }
    }

    public static ShortcutInfo? ReadShortcut(string shortcutPath)
    {
        IShellLinkW? link = null;
        try
        {
            link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(shortcutPath, 0);
            var target = new StringBuilder(4096);
            var args = new StringBuilder(2048);
            var workDir = new StringBuilder(2048);
            var description = new StringBuilder(1024);
            var iconPath = new StringBuilder(2048);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            link.GetArguments(args, args.Capacity);
            link.GetWorkingDirectory(workDir, workDir.Capacity);
            link.GetDescription(description, description.Capacity);
            link.GetIconLocation(iconPath, iconPath.Capacity, out _);
            var aumid = ReadStoreAppUserModelId(shortcutPath) ?? string.Empty;
            return new ShortcutInfo(
                shortcutPath,
                target.ToString(),
                args.ToString(),
                workDir.ToString(),
                iconPath.ToString(),
                description.ToString(),
                aumid);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (link is not null)
                Marshal.ReleaseComObject(link);
        }
    }
}
