using System.Runtime.InteropServices;

namespace Gubb.Hosting.Win32;

// These declarations mirror the Windows SDK UIAutomationCore.idl vtables.
[ComImport, Guid("D6DD68D1-86FD-4332-8666-9ABEDEA2D24C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IRawElementProviderSimpleNative
{
    [PreserveSig] int get_ProviderOptions(out int providerOptions);
    [PreserveSig] int GetPatternProvider(int patternId, [MarshalAs(UnmanagedType.IUnknown)] out object? provider);
    [PreserveSig] int GetPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object? value);
    [PreserveSig] int get_HostRawElementProvider([MarshalAs(UnmanagedType.Interface)] out IRawElementProviderSimpleNative? provider);
}

[ComImport, Guid("F7063DA8-8359-439C-9297-BBC5299A7D87"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IRawElementProviderFragmentNative
{
    [PreserveSig] int Navigate(int direction, [MarshalAs(UnmanagedType.Interface)] out IRawElementProviderFragmentNative? provider);
    [PreserveSig] int GetRuntimeId([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] out int[]? runtimeId);
    [PreserveSig] int get_BoundingRectangle(out UiaRect bounds);
    [PreserveSig] int GetEmbeddedFragmentRoots([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] out object[]? roots);
    [PreserveSig] int SetFocus();
    [PreserveSig] int get_FragmentRoot([MarshalAs(UnmanagedType.Interface)] out IRawElementProviderFragmentRootNative? root);
}

[ComImport, Guid("620CE2A5-AB8F-40A9-86CB-DE3C75599B58"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IRawElementProviderFragmentRootNative
    : IRawElementProviderFragmentNative
{
    [PreserveSig] int ElementProviderFromPoint(double x, double y, [MarshalAs(UnmanagedType.Interface)] out IRawElementProviderFragmentNative? provider);
    [PreserveSig] int GetFocus([MarshalAs(UnmanagedType.Interface)] out IRawElementProviderFragmentNative? provider);
}

[ComImport, Guid("54FCB24B-E18E-47A2-B4D3-ECCBE77599A2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IInvokeProviderNative
{
    [PreserveSig] int Invoke();
}

[ComImport, Guid("FB8B03AF-3BDF-48D4-BD36-1A65793BE168"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISelectionProviderNative
{
    [PreserveSig] int GetSelection([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] out object[]? selection);
    [PreserveSig] int get_CanSelectMultiple([MarshalAs(UnmanagedType.Bool)] out bool value);
    [PreserveSig] int get_IsSelectionRequired([MarshalAs(UnmanagedType.Bool)] out bool value);
}

[ComImport, Guid("2ACAD808-B2D4-452D-A407-91FF1AD167B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISelectionItemProviderNative
{
    [PreserveSig] int Select();
    [PreserveSig] int AddToSelection();
    [PreserveSig] int RemoveFromSelection();
    [PreserveSig] int get_IsSelected([MarshalAs(UnmanagedType.Bool)] out bool value);
    [PreserveSig] int get_SelectionContainer([MarshalAs(UnmanagedType.Interface)] out IRawElementProviderSimpleNative? container);
}

[ComImport, Guid("D847D3A5-CAB0-4A98-8C32-ECB45C59AD24"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IExpandCollapseProviderNative
{
    [PreserveSig] int Expand();
    [PreserveSig] int Collapse();
    [PreserveSig] int get_ExpandCollapseState(out int state);
}

[ComImport, Guid("56D00BD0-C4F4-433C-A836-1A52A57E0892"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IToggleProviderNative
{
    [PreserveSig] int Toggle();
    [PreserveSig] int get_ToggleState(out int state);
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct UiaRect(double left, double top, double width, double height)
{
    internal readonly double Left = left;
    internal readonly double Top = top;
    internal readonly double Width = width;
    internal readonly double Height = height;
}

internal static class Win32AccessibilityConstants
{
    internal const uint WmGetObject = 0x003D;
    internal const int UiaRootObjectId = -25;
    internal const int AppendRuntimeId = 3;
    internal const int S_OK = 0;
    internal const int S_FALSE = 1;
    internal const int E_FAIL = unchecked((int)0x80004005);
    internal const int E_INVALIDARG = unchecked((int)0x80070057);
    internal const int E_NOTIMPL = unchecked((int)0x80004001);
    internal const int UiaEElementNotEnabled = unchecked((int)0x80040200);
    internal const int UiaEElementNotAvailable = unchecked((int)0x80040201);
    internal const int RpcEWrongThread = unchecked((int)0x8001010E);
    internal const int RpcECantCalloutInInputSyncCall = unchecked((int)0x8001010D);

    internal const int ProviderOptionsServerSideProvider = 0x2;
    internal const int ProviderOptionsUseComThreading = 0x20;

    internal const int NavigateParent = 0;
    internal const int NavigateNextSibling = 1;
    internal const int NavigatePreviousSibling = 2;
    internal const int NavigateFirstChild = 3;
    internal const int NavigateLastChild = 4;

    internal const int PatternInvoke = 10000;
    internal const int PatternSelection = 10001;
    internal const int PatternExpandCollapse = 10005;
    internal const int PatternSelectionItem = 10010;
    internal const int PatternValue = 10002;
    internal const int PatternText = 10014;
    internal const int PatternToggle = 10015;

    internal const int PropertyControlType = 30003;
    internal const int PropertyName = 30005;
    internal const int PropertyHasKeyboardFocus = 30008;
    internal const int PropertyIsKeyboardFocusable = 30009;
    internal const int PropertyIsEnabled = 30010;
    internal const int PropertyAutomationId = 30011;
    internal const int PropertyIsControlElement = 30016;
    internal const int PropertyIsContentElement = 30017;
    internal const int PropertyIsOffscreen = 30022;
    internal const int PropertyExpandCollapseState = 30070;
    internal const int PropertySelectionItemIsSelected = 30079;
    internal const int PropertySelectionItemContainer = 30080;
    internal const int PropertyLiveSetting = 30135;
    internal const int PropertyBoundingRectangle = 30001;
    internal const int PropertyValue = 30045;
    internal const int PropertyIsPassword = 30019;
    internal const int PropertyToggleState = 30086;

    internal const int ControlTypeButton = 50000;
    internal const int ControlTypeToolBar = 50021;
    internal const int ControlTypeTree = 50023;
    internal const int ControlTypeTreeItem = 50024;
    internal const int ControlTypeEdit = 50004;
    internal const int ControlTypeDocument = 50030;
    internal const int ControlTypeText = 50020;
    internal const int ControlTypeWindow = 50032;
    internal const int ControlTypeCheckBox = 50002;
    internal const int ControlTypeComboBox = 50003;
    internal const int ControlTypeListItem = 50007;
    internal const int ControlTypeList = 50008;
    internal const int ControlTypeRadioButton = 50013;
    internal const int ControlTypeGroup = 50026;

    internal const int EventAutomationFocusChanged = 20005;
    internal const int EventStructureChanged = 20002;
    internal const int EventTextSelectionChanged = 20014;
    internal const int EventTextChanged = 20015;
    internal const int EventNotification = 20035;
    internal const int EventSelectionItemSelected = 20012;

    internal const int LiveSettingPolite = 1;
    internal const int NotificationKindOther = 4;
    internal const int NotificationProcessingMostRecent = 3;
}

internal static class Win32AccessibilityNativeMethods
{
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern nint DefWindowProcW(nint hwnd, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { internal int X; internal int Y; }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ClientToScreen(nint hwnd, ref Point point);

    [DllImport("UIAutomationCore.dll", ExactSpelling = true)]
    internal static extern nint UiaReturnRawElementProvider(nint hwnd, nuint wParam, nint lParam,
        [MarshalAs(UnmanagedType.Interface)] IRawElementProviderSimpleNative? provider);

    [DllImport("UIAutomationCore.dll", ExactSpelling = true)]
    internal static extern int UiaHostProviderFromHwnd(nint hwnd,
        [MarshalAs(UnmanagedType.Interface)] out IRawElementProviderSimpleNative? provider);

    [DllImport("UIAutomationCore.dll", ExactSpelling = true)]
    internal static extern int UiaDisconnectProvider([MarshalAs(UnmanagedType.Interface)] IRawElementProviderSimpleNative provider);

    [DllImport("UIAutomationCore.dll", ExactSpelling = true)]
    internal static extern int UiaRaiseAutomationEvent([MarshalAs(UnmanagedType.Interface)] IRawElementProviderSimpleNative provider, int eventId);

    [DllImport("UIAutomationCore.dll", ExactSpelling = true)]
    internal static extern int UiaRaiseAutomationPropertyChangedEvent([MarshalAs(UnmanagedType.Interface)] IRawElementProviderSimpleNative provider,
        int propertyId, [MarshalAs(UnmanagedType.Struct)] object oldValue, [MarshalAs(UnmanagedType.Struct)] object newValue);

    [DllImport("UIAutomationCore.dll", ExactSpelling = true)]
    internal static extern int UiaRaiseStructureChangedEvent([MarshalAs(UnmanagedType.Interface)] IRawElementProviderSimpleNative provider,
        int structureChangeType, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] int[]? runtimeId, int runtimeIdLength);

    [DllImport("UIAutomationCore.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int UiaRaiseNotificationEvent([MarshalAs(UnmanagedType.Interface)] IRawElementProviderSimpleNative provider,
        int notificationKind, int notificationProcessing, [MarshalAs(UnmanagedType.BStr)] string? displayString,
        [MarshalAs(UnmanagedType.BStr)] string activityId);
}
