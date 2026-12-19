using System.Runtime.InteropServices;
using Gubb.Hosting;

namespace Gubb.Hosting.Win32;

internal readonly record struct Win32FileTypeFilter(string Name, string Pattern);

internal static unsafe class Win32FolderPicker
{
    private static readonly Guid FileOpenDialogClass = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    private static readonly Guid FileOpenDialogInterface = new("D57C7288-D4AD-4768-BE02-9D969532D960");
    private static readonly Guid FileSaveDialogClass = new("C0B4E2F3-BA21-4773-8DBA-335EC946EB8B");
    private static readonly Guid FileSaveDialogInterface = new("84BCCD23-5FDE-4CDB-AEA4-AF64B83D78AB");
    private static readonly Guid ShellItemInterface = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private const uint ClsctxInprocServer = 1;
    private const uint CoInitApartmentThreaded = 2;
    private const uint FosOverwritePrompt = 0x00000002;
    private const uint FosNoChangeDir = 0x00000008;
    private const uint FosPickFolders = 0x00000020;
    private const uint FosForceFileSystem = 0x00000040;
    private const uint FosAllNonStorageItems = 0x00000080;
    private const uint FosAllowMultiSelect = 0x00000200;
    private const uint FosPathMustExist = 0x00000800;
    private const uint FosFileMustExist = 0x00001000;
    private const uint SigdnFileSystemPath = 0x80058000;
    private const int HResultCancelled = unchecked((int)0x800704C7);

    internal static string? PickFolder(UiWindow owner) => Pick(owner, PickerKind.Folder, null, null);

    internal static string? PickFolder(UiWindow owner, string? startingDirectory) =>
        Pick(owner, PickerKind.Folder, null, null, startingDirectory, ownerModalReserved: true);

    internal static string? PickOpenFile(UiWindow owner, string? suggestedName,
        IReadOnlyList<Win32FileTypeFilter>? filters)
        => Pick(owner, PickerKind.OpenFile, suggestedName, filters, null);

    internal static string? PickSaveFile(UiWindow owner, string? suggestedName,
        IReadOnlyList<Win32FileTypeFilter>? filters)
        => Pick(owner, PickerKind.SaveFile, suggestedName, filters, null);

    private static string? Pick(UiWindow owner, PickerKind kind, string? suggestedName,
        IReadOnlyList<Win32FileTypeFilter>? filters, string? startingDirectory = null,
        bool ownerModalReserved = false)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (suggestedName?.Contains('\0') == true)
            throw new ArgumentException("The suggested filename cannot contain a null character.", nameof(suggestedName));
        Win32FileTypeFilter[]? filterSnapshot = filters?.ToArray();
        if (filterSnapshot is not null)
        {
            foreach (Win32FileTypeFilter filter in filterSnapshot)
            {
                if (string.IsNullOrWhiteSpace(filter.Name) || filter.Name.Contains('\0'))
                    throw new ArgumentException("File type filter descriptions must be non-empty and cannot contain a null character.", nameof(filters));
                if (string.IsNullOrWhiteSpace(filter.Pattern) || filter.Pattern.Contains('\0'))
                    throw new ArgumentException("File type filter patterns must be non-empty and cannot contain a null character.", nameof(filters));
            }
        }
        Win32NativeWindow native = owner.GetOpenNativeWindow<Win32NativeWindow>();
        if (!ownerModalReserved && owner.IsNativePickerAdmissionBlocked)
            throw new InvalidOperationException("A native file picker cannot start while another modal operation is active for this window.");
        if (native.Handle == 0) throw new InvalidOperationException("The owner has no live Win32 window handle.");
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException(kind == PickerKind.Folder
                ? "Win32 folder picking requires the owner STA thread."
                : "Win32 file picking requires the owner STA thread.");

        string? result;
        using (owner.EnterNativeOperation())
        {
            result = Show(owner, native.Handle, kind, suggestedName, filterSnapshot, startingDirectory);
        }
        return owner.NativeIsOpen ? result : null;
    }

    private static string? Show(UiWindow owner, nint ownerHandle, PickerKind kind, string? suggestedName,
        Win32FileTypeFilter[]? filters, string? startingDirectory)
    {
        nint dialog = 0;
        nint shellItem = 0;
        nint startingFolder = 0;
        nint path = 0;
        bool ownerClosing = false;
        bool showing = false;
        bool comInitialised = false;
        Action closeDialog = () =>
        {
            if (ownerClosing) return;
            ownerClosing = true;
            if (!showing || dialog == 0) return;
            int closeResult = InvokeClose(dialog, HResultCancelled);
            if (closeResult < 0 && closeResult != HResultCancelled) Marshal.ThrowExceptionForHR(closeResult);
        };

        owner.RegisterNativeClosing(closeDialog);
        try
        {
            int initialiseResult = CoInitializeEx(0, CoInitApartmentThreaded);
            if (initialiseResult < 0) Marshal.ThrowExceptionForHR(initialiseResult);
            comInitialised = true;

            Guid classId = kind == PickerKind.SaveFile ? FileSaveDialogClass : FileOpenDialogClass;
            Guid interfaceId = kind == PickerKind.SaveFile ? FileSaveDialogInterface : FileOpenDialogInterface;
            ThrowIfFailed(CoCreateInstance(classId, 0, ClsctxInprocServer, interfaceId, out dialog));

            uint options = 0;
            ThrowIfFailed(InvokeGetOptions(dialog, &options));
            if (kind == PickerKind.Folder)
            {
                options = (options & ~(FosAllowMultiSelect | FosAllNonStorageItems)) |
                    FosNoChangeDir | FosPickFolders | FosForceFileSystem | FosPathMustExist;
            }
            else
            {
                options &= ~(FosAllowMultiSelect | FosAllNonStorageItems | FosPickFolders |
                    FosFileMustExist | FosOverwritePrompt);
                options |= FosNoChangeDir | FosForceFileSystem | FosPathMustExist |
                    (kind == PickerKind.OpenFile ? FosFileMustExist : FosOverwritePrompt);
            }
            ThrowIfFailed(InvokeSetOptions(dialog, options));

            if (kind == PickerKind.Folder && startingDirectory is not null)
            {
                ThrowIfFailed(SHCreateItemFromParsingName(startingDirectory, 0, ShellItemInterface, out startingFolder));
                ThrowIfFailed(InvokeSetFolder(dialog, startingFolder));
            }

            if (suggestedName is not null)
            {
                nint name = Marshal.StringToCoTaskMemUni(suggestedName);
                try { ThrowIfFailed(InvokeSetFileName(dialog, (char*)name)); }
                finally { CoTaskMemFree(name); }
            }
            if (filters is { Length: > 0 }) SetFileTypes(dialog, filters);

            if (ownerClosing || !owner.NativeIsOpen) return null;
            showing = true;
            int showResult = InvokeShow(dialog, ownerHandle);
            showing = false;
            if (showResult == HResultCancelled) return null;
            ThrowIfFailed(showResult);
            if (ownerClosing || !owner.NativeIsOpen) return null;

            ThrowIfFailed(InvokeGetResult(dialog, &shellItem));
            ThrowIfFailed(InvokeGetDisplayName(shellItem, SigdnFileSystemPath, &path));
            return Marshal.PtrToStringUni(path) ?? throw new InvalidOperationException("The picker returned a null filesystem path.");
        }
        finally
        {
            showing = false;
            try
            {
                if (path != 0) CoTaskMemFree(path);
                if (startingFolder != 0) Release(startingFolder);
                if (shellItem != 0) Release(shellItem);
                if (dialog != 0) Release(dialog);
            }
            finally
            {
                try { if (comInitialised) CoUninitialize(); }
                finally { owner.UnregisterNativeClosing(closeDialog); }
            }
        }
    }

    private static void SetFileTypes(nint dialog, Win32FileTypeFilter[] filters)
    {
        int count = filters.Length;
        nuint byteCount = checked((nuint)count * (nuint)sizeof(FilterSpec));
        nint nativeFiltersMemory = Marshal.AllocCoTaskMem(checked((int)byteCount));
        var nativeFilters = (FilterSpec*)nativeFiltersMemory;
        new Span<FilterSpec>(nativeFilters, count).Clear();
        try
        {
            for (int i = 0; i < count; i++)
            {
                Win32FileTypeFilter filter = filters[i];
                nativeFilters[i].Name = (char*)Marshal.StringToCoTaskMemUni(filter.Name);
                nativeFilters[i].Pattern = (char*)Marshal.StringToCoTaskMemUni(filter.Pattern);
            }
            ThrowIfFailed(InvokeSetFileTypes(dialog, checked((uint)count), nativeFilters));
        }
        finally
        {
            for (int i = 0; i < count; i++)
            {
                if (nativeFilters[i].Name != null) CoTaskMemFree((nint)nativeFilters[i].Name);
                if (nativeFilters[i].Pattern != null) CoTaskMemFree((nint)nativeFilters[i].Pattern);
            }
            CoTaskMemFree(nativeFiltersMemory);
        }
    }

    private static void ThrowIfFailed(int hresult) { if (hresult < 0) Marshal.ThrowExceptionForHR(hresult); }

    private static int InvokeShow(nint self, nint owner) => ((delegate* unmanaged[Stdcall]<nint, nint, int>*)VTable(self))[3](self, owner);
    private static int InvokeSetFileTypes(nint self, uint count, FilterSpec* filters) => ((delegate* unmanaged[Stdcall]<nint, uint, FilterSpec*, int>*)VTable(self))[4](self, count, filters);
    private static int InvokeSetOptions(nint self, uint options) => ((delegate* unmanaged[Stdcall]<nint, uint, int>*)VTable(self))[9](self, options);
    private static int InvokeGetOptions(nint self, uint* options) => ((delegate* unmanaged[Stdcall]<nint, uint*, int>*)VTable(self))[10](self, options);
    private static int InvokeSetFolder(nint self, nint folder) => ((delegate* unmanaged[Stdcall]<nint, nint, int>*)VTable(self))[12](self, folder);
    private static int InvokeSetFileName(nint self, char* name) => ((delegate* unmanaged[Stdcall]<nint, char*, int>*)VTable(self))[15](self, name);
    private static int InvokeGetResult(nint self, nint* item) => ((delegate* unmanaged[Stdcall]<nint, nint*, int>*)VTable(self))[20](self, item);
    private static int InvokeClose(nint self, int result) => ((delegate* unmanaged[Stdcall]<nint, int, int>*)VTable(self))[23](self, result);
    private static int InvokeGetDisplayName(nint self, uint nameType, nint* value) => ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>*)VTable(self))[5](self, nameType, value);
    private static uint Release(nint self) => ((delegate* unmanaged[Stdcall]<nint, uint>*)VTable(self))[2](self);
    private static nint VTable(nint self) => *(nint*)self;

    private enum PickerKind { Folder, OpenFile, SaveFile }

    [StructLayout(LayoutKind.Sequential)]
    private struct FilterSpec
    {
        internal char* Name;
        internal char* Pattern;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint coInit);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string path,
        nint bindContext, in Guid iid, out nint item);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoTaskMemFree(nint memory);
}
