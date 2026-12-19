using System.Globalization;
using System.Runtime.InteropServices;
using Gubb.Controls;
using Gubb.Hosting;

namespace Gubb.Hosting.Win32;

internal sealed class Win32AccessibilitySession
{
    private readonly Win32NativeWindow _native;
    private readonly UiWindow _window;
    private readonly Win32AccessibilityProjection _projection;
    private readonly Dictionary<int, Win32AccessibilityElement> _elements = [];
    private readonly HashSet<Win32AccessibilityElement> _pendingDisconnects = [];
    private readonly Dictionary<int, LogicalBounds> _screenBounds = [];
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private Win32AccessibleSnapshot? _snapshot;
    private bool _available = true;
    private bool _ending;
    private nint _clearProviderHwnd;

    internal Win32AccessibilitySession(Win32NativeWindow native, UiWindow window, Win32AccessibilityOptions options)
    {
        _native = native;
        _window = window;
        _projection = new Win32AccessibilityProjection(window, options);
        Root = new Win32AccessibilityRoot(this);
        _elements.Add(1, Root);
    }

    internal bool IsAvailable => _available;
    internal nint Handle => _native.AccessibilityHandle;
    internal Win32AccessibilityRoot Root { get; }
    internal Win32AccessibleSnapshot Snapshot
    {
        get
        {
            VerifySnapshotAccess();
            return _snapshot ?? throw ElementNotAvailable();
        }
    }

    internal void CaptureInitialSnapshot()
    {
        VerifyAvailable();
        _snapshot = _projection.Capture();
        foreach (Win32AccessibleNode node in _snapshot.Nodes.Values)
            _screenBounds[node.Id] = _native.ToScreen(node.Bounds);
    }

    internal nint ReturnRoot(nint hwnd, nuint wParam, nint lParam)
    {
        if (!_available || hwnd == 0 || unchecked((int)lParam) != Win32AccessibilityConstants.UiaRootObjectId)
            return Win32AccessibilityNativeMethods.DefWindowProcW(hwnd, Win32AccessibilityConstants.WmGetObject, wParam, lParam);
        return Win32AccessibilityNativeMethods.UiaReturnRawElementProvider(hwnd, wParam, lParam, Root);
    }

    internal Win32AccessibilityElement Element(int id)
    {
        if (id == 1) return Root;
        if (_elements.TryGetValue(id, out Win32AccessibilityElement? existing) && _pendingDisconnects.Contains(existing))
            _elements[id] = new Win32AccessibilityElement(this, id);
        if (!_elements.TryGetValue(id, out Win32AccessibilityElement? element))
        {
            element = new Win32AccessibilityElement(this, id);
            _elements.Add(id, element);
        }
        return element;
    }

    internal bool Act(int id, Win32AccessibleAction action, long documentGeneration, long textRevision = 0,
        int start = 0, int length = 0, string? value = null, int visualLine = -1, bool alignBottom = false)
    {
        if (!CanAccess || _window.IsOwnerModalInputBlocked) return false;
        if (action == Win32AccessibleAction.Invoke)
        {
            long ownerModalInputRevision = _window.OwnerModalInputRevision;
            return _native.Posts.TryPost(() =>
            {
                if (!CanAccess || _window.IsOwnerModalInputBlocked ||
                    _window.OwnerModalInputRevision != ownerModalInputRevision) return;
                _projection.TryAct(id, action, documentGeneration, textRevision, start, length, value, visualLine, alignBottom);
            });
        }
        return _projection.TryAct(id, action, documentGeneration, textRevision, start, length, value, visualLine, alignBottom);
    }

    internal LogicalBounds ToScreen(LogicalBounds contentBounds) => _native.ToScreen(contentBounds);
    internal (double X, double Y) ToContent(double screenX, double screenY) => _native.ToContent(screenX, screenY);

    internal void RefreshSnapshot()
    {
        if (!_available) return;
        VerifyAccess();
        Win32AccessibleSnapshot previous = Snapshot;
        Win32AccessibleSnapshot current = _projection.Capture();
        _snapshot = current;

        RaiseStructureChanges(previous, current);
        RaiseFocusChanges(previous, current);
        RaiseNodeChanges(previous, current);
        RaiseStatusChange(previous, current);
        DisconnectRemoved(previous, current);
    }

    internal void OnWindowDestroyed(nint hwnd)
    {
        if (!_available) return;
        _available = false;
        if (hwnd != 0)
            Win32AccessibilityNativeMethods.UiaReturnRawElementProvider(hwnd, 0, 0, null);
        QueueRetirement();
    }

    internal void OnContextRetained(nint hwnd)
    {
        if (!_available) return;
        _available = false;
        _clearProviderHwnd = hwnd;
        QueueRetirement();
    }

    internal bool Retire()
    {
        if (_native.IsInNativeCallback)
        {
            _native.ScheduleAccessibilityRetirementRetry(this);
            return false;
        }
        bool complete = true;
        foreach (Win32AccessibilityElement element in _pendingDisconnects.ToArray())
        {
            int hr = Win32AccessibilityNativeMethods.UiaDisconnectProvider(element);
            if (hr < 0) { complete = false; continue; }
            _pendingDisconnects.Remove(element);
            if (_elements.TryGetValue(element.Id, out Win32AccessibilityElement? current) && ReferenceEquals(current, element))
                _elements.Remove(element.Id);
        }
        if (!_ending)
        {
            if (!complete) _native.ScheduleAccessibilityRetirementRetry(this);
            return complete;
        }
        if (_clearProviderHwnd != 0)
        {
            Win32AccessibilityNativeMethods.UiaReturnRawElementProvider(_clearProviderHwnd, 0, 0, null);
            _clearProviderHwnd = 0;
        }
        foreach (KeyValuePair<int, Win32AccessibilityElement> pair in _elements.ToArray())
        {
            if (_pendingDisconnects.Contains(pair.Value)) continue;
            int hr = Win32AccessibilityNativeMethods.UiaDisconnectProvider(pair.Value);
            if (hr < 0) { complete = false; _pendingDisconnects.Add(pair.Value); continue; }
            _elements.Remove(pair.Key);
        }
        if (!complete) { _native.ScheduleAccessibilityRetirementRetry(this); return false; }
        _native.AccessibilityRetired(this);
        return true;
    }

    internal void VerifyAvailable() => VerifyAccess();

    internal void VerifySnapshotAccess()
    {
        if (!_available) throw ElementNotAvailable();
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new COMException("The UI Automation request was made from the wrong apartment.", Win32AccessibilityConstants.RpcEWrongThread);
    }

    internal void VerifyAccess()
    {
        VerifySnapshotAccess();
        if (_native.IsInNativeCallback)
            throw new COMException("The UI Automation request is not available during a native callback.", Win32AccessibilityConstants.UiaEElementNotEnabled);
    }

    private bool CanAccess => _available && Environment.CurrentManagedThreadId == _ownerThread && !_native.IsInNativeCallback;

    private void QueueRetirement()
    {
        if (_ending) return;
        _ending = true;
        _native.QueueAccessibilityRetirement(this);
    }

    private void RaiseStructureChanges(Win32AccessibleSnapshot previous, Win32AccessibleSnapshot current)
    {
        foreach (KeyValuePair<int, Win32AccessibleNode> pair in current.Nodes)
        {
            if (!previous.Nodes.TryGetValue(pair.Key, out Win32AccessibleNode? oldNode) || oldNode.Children.SequenceEqual(pair.Value.Children)) continue;
            int[]? runtimeId = pair.Key == 1 ? null : [Win32AccessibilityConstants.AppendRuntimeId, pair.Key];
            Win32AccessibilityNativeMethods.UiaRaiseStructureChangedEvent(Element(pair.Key), 2, runtimeId, runtimeId?.Length ?? 0);
        }
    }

    private void RaiseFocusChanges(Win32AccessibleSnapshot previous, Win32AccessibleSnapshot current)
    {
        if (previous.FocusedId == current.FocusedId) return;
        if (previous.FocusedId != 0 && previous.Nodes.TryGetValue(previous.FocusedId, out _))
            Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(Element(previous.FocusedId),
                Win32AccessibilityConstants.PropertyHasKeyboardFocus, true, false);
        if (current.FocusedId != 0 && current.Nodes.TryGetValue(current.FocusedId, out _))
        {
            Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(Element(current.FocusedId),
                Win32AccessibilityConstants.PropertyHasKeyboardFocus, false, true);
            Win32AccessibilityNativeMethods.UiaRaiseAutomationEvent(Element(current.FocusedId), Win32AccessibilityConstants.EventAutomationFocusChanged);
        }
    }

    private void RaiseNodeChanges(Win32AccessibleSnapshot previous, Win32AccessibleSnapshot current)
    {
        foreach (KeyValuePair<int, Win32AccessibleNode> pair in current.Nodes)
        {
            if (!previous.Nodes.TryGetValue(pair.Key, out Win32AccessibleNode? oldNode))
            {
                _screenBounds[pair.Key] = _native.ToScreen(pair.Value.Bounds);
                continue;
            }
            Win32AccessibleNode node = pair.Value;
            Win32AccessibilityElement element = Element(pair.Key);
            if (oldNode.Name != node.Name)
                Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(element,
                    Win32AccessibilityConstants.PropertyName, oldNode.Name, node.Name);
            if (oldNode.Enabled != node.Enabled)
                Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(element,
                    Win32AccessibilityConstants.PropertyIsEnabled, oldNode.Enabled, node.Enabled);
            LogicalBounds oldBounds = _screenBounds.TryGetValue(pair.Key, out LogicalBounds previousBounds)
                ? previousBounds : _native.ToScreen(oldNode.Bounds);
            LogicalBounds newBounds = _native.ToScreen(node.Bounds);
            RaiseOffscreenAndBoundsChanges(oldNode.IsOffscreen, node.IsOffscreen, oldBounds, newBounds,
                (propertyId, oldValue, newValue) =>
                    Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(
                        element, propertyId, oldValue, newValue));
            _screenBounds[pair.Key] = newBounds;
            if (oldNode.Selected != node.Selected && IsSelectionItem(node.Role))
            {
                Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(element,
                    Win32AccessibilityConstants.PropertySelectionItemIsSelected, oldNode.Selected, node.Selected);
                if (node.Selected)
                    Win32AccessibilityNativeMethods.UiaRaiseAutomationEvent(element, Win32AccessibilityConstants.EventSelectionItemSelected);
            }
            if (oldNode.Expanded != node.Expanded && node.Expanded.HasValue)
                Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(element,
                    Win32AccessibilityConstants.PropertyExpandCollapseState, oldNode.Expanded == true ? 1 : 0, node.Expanded.Value ? 1 : 0);
            if (oldNode.ToggleState != node.ToggleState && node.ToggleState.HasValue)
                Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(element,
                    Win32AccessibilityConstants.PropertyToggleState, oldNode.ToggleState ?? 0, node.ToggleState.Value);
            if (oldNode.Text is not { } oldText || node.Text is not { } text) continue;
            if (node.Role == Win32AccessibleRole.Document)
            {
                if (oldText.Value != text.Value)
                    Win32AccessibilityNativeMethods.UiaRaiseAutomationEvent(element, Win32AccessibilityConstants.EventTextChanged);
                if (oldText.SelectionStart != text.SelectionStart || oldText.SelectionLength != text.SelectionLength ||
                    oldText.CaretVisualLine != text.CaretVisualLine)
                    Win32AccessibilityNativeMethods.UiaRaiseAutomationEvent(element, Win32AccessibilityConstants.EventTextSelectionChanged);
            }
            else if (node.Role == Win32AccessibleRole.Edit && oldText.Value != text.Value)
                Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(element,
                    Win32AccessibilityConstants.PropertyValue, oldText.Value, text.Value);
            else if (node.Role is Win32AccessibleRole.ComboBox or Win32AccessibleRole.DropDownList && oldText.Value != text.Value)
                Win32AccessibilityNativeMethods.UiaRaiseAutomationPropertyChangedEvent(element,
                    Win32AccessibilityConstants.PropertyValue, oldText.Value, text.Value);
        }
    }

    internal static void RaiseOffscreenAndBoundsChanges(bool oldIsOffscreen, bool newIsOffscreen,
        LogicalBounds oldBounds, LogicalBounds newBounds, Action<int, object, object> raise)
    {
        if (oldIsOffscreen != newIsOffscreen)
            raise(Win32AccessibilityConstants.PropertyIsOffscreen, oldIsOffscreen, newIsOffscreen);
        if (oldBounds != newBounds)
            raise(Win32AccessibilityConstants.PropertyBoundingRectangle,
                new[] { oldBounds.X, oldBounds.Y, oldBounds.Width, oldBounds.Height },
                new[] { newBounds.X, newBounds.Y, newBounds.Width, newBounds.Height });
    }

    private void RaiseStatusChange(Win32AccessibleSnapshot previous, Win32AccessibleSnapshot current)
    {
        if (current.StatusId == 0 || !current.Nodes.TryGetValue(current.StatusId, out Win32AccessibleNode? status)) return;
        string? oldText = previous.StatusId == current.StatusId && previous.Nodes.TryGetValue(current.StatusId, out Win32AccessibleNode? oldStatus)
            ? oldStatus.Name : null;
        if (string.Equals(oldText, status.Name, StringComparison.Ordinal)) return;
        Win32AccessibilityNativeMethods.UiaRaiseNotificationEvent(Element(current.StatusId),
            Win32AccessibilityConstants.NotificationKindOther, Win32AccessibilityConstants.NotificationProcessingMostRecent,
            status.Name, current.StatusId.ToString(CultureInfo.InvariantCulture));
    }

    private void DisconnectRemoved(Win32AccessibleSnapshot previous, Win32AccessibleSnapshot current)
    {
        foreach (int id in previous.Nodes.Keys)
        {
            if (id == 1 || current.Nodes.ContainsKey(id)) continue;
            if (_elements.TryGetValue(id, out Win32AccessibilityElement? element))
            {
                int hr = Win32AccessibilityNativeMethods.UiaDisconnectProvider(element);
                if (hr < 0)
                {
                    _pendingDisconnects.Add(element);
                    _native.ScheduleAccessibilityRetirementRetry(this);
                }
                else _elements.Remove(id);
            }
            _screenBounds.Remove(id);
        }
    }

    private static COMException ElementNotAvailable() => new("The UI Automation element is no longer available.", Win32AccessibilityConstants.UiaEElementNotAvailable);
    internal static bool IsSelectionItem(Win32AccessibleRole role) => role is Win32AccessibleRole.TreeItem or
        Win32AccessibleRole.RadioButton or Win32AccessibleRole.ListItem or Win32AccessibleRole.ComboBoxItem;
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal partial class Win32AccessibilityElement : StandardOleMarshalObject,
    IRawElementProviderSimpleNative, IRawElementProviderFragmentNative,
    IInvokeProviderNative, ISelectionProviderNative, ISelectionItemProviderNative,
    IExpandCollapseProviderNative, IToggleProviderNative
{
    internal Win32AccessibilityElement(Win32AccessibilitySession session, int id) { Session = session; Id = id; }

    internal Win32AccessibilitySession Session { get; }
    internal int Id { get; }
    internal Win32AccessibleNode RequireNode()
    {
        Win32AccessibleSnapshot snapshot = Session.Snapshot;
        return snapshot.Nodes.TryGetValue(Id, out Win32AccessibleNode? node) ? node : throw new COMException(
            "The UI Automation element is no longer available.", Win32AccessibilityConstants.UiaEElementNotAvailable);
    }

    int IRawElementProviderSimpleNative.get_ProviderOptions(out int providerOptions)
    {
        providerOptions = Win32AccessibilityConstants.ProviderOptionsServerSideProvider | Win32AccessibilityConstants.ProviderOptionsUseComThreading;
        try { Session.VerifySnapshotAccess(); return Win32AccessibilityConstants.S_OK; }
        catch (COMException error) { return error.HResult; }
    }

    int IRawElementProviderSimpleNative.GetPatternProvider(int patternId, out object? provider)
    {
        provider = null;
        try
        {
            Win32AccessibleNode node = RequireNode();
            bool supported = patternId switch
            {
                Win32AccessibilityConstants.PatternInvoke => node.Role == Win32AccessibleRole.Button,
                Win32AccessibilityConstants.PatternSelection => node.Role is Win32AccessibleRole.Tree or Win32AccessibleRole.RadioGroup or Win32AccessibleRole.List or Win32AccessibleRole.ComboBox or Win32AccessibleRole.DropDownList,
                Win32AccessibilityConstants.PatternSelectionItem => node.Role is Win32AccessibleRole.TreeItem or Win32AccessibleRole.RadioButton or Win32AccessibleRole.ListItem or Win32AccessibleRole.ComboBoxItem,
                Win32AccessibilityConstants.PatternExpandCollapse => node.Role is Win32AccessibleRole.ComboBox or Win32AccessibleRole.DropDownList ||
                    node.Role == Win32AccessibleRole.TreeItem && node.Expanded.HasValue,
                Win32AccessibilityConstants.PatternToggle => node.Role == Win32AccessibleRole.CheckBox,
                Win32AccessibilityConstants.PatternText => node.Role == Win32AccessibleRole.Document && node.Text is not null,
                Win32AccessibilityConstants.PatternValue => (node.Role is Win32AccessibleRole.Edit or Win32AccessibleRole.ComboBox) && node.Text is not null,
                _ => false
            };
            if (supported) provider = this;
            return Win32AccessibilityConstants.S_OK;
        }
        catch (COMException error) { return error.HResult; }
    }

    int IRawElementProviderSimpleNative.GetPropertyValue(int propertyId, out object? value)
    {
        value = null;
        try
        {
            Win32AccessibleNode node = RequireNode();
            value = propertyId switch
            {
                Win32AccessibilityConstants.PropertyControlType => ControlType(node.Role),
                Win32AccessibilityConstants.PropertyName => node.Name,
                Win32AccessibilityConstants.PropertyAutomationId => Id.ToString(CultureInfo.InvariantCulture),
                Win32AccessibilityConstants.PropertyIsEnabled => node.Enabled,
                Win32AccessibilityConstants.PropertyIsKeyboardFocusable => node.Focusable,
                Win32AccessibilityConstants.PropertyHasKeyboardFocus => Session.Snapshot.FocusedId == Id,
                Win32AccessibilityConstants.PropertyIsOffscreen => node.IsOffscreen,
                Win32AccessibilityConstants.PropertyIsPassword => node.IsPassword,
                Win32AccessibilityConstants.PropertyToggleState when node.Role == Win32AccessibleRole.CheckBox => node.ToggleState ?? 0,
                Win32AccessibilityConstants.PropertyValue when node.Text is not null => node.Text.Value,
                Win32AccessibilityConstants.PropertyIsControlElement => true,
                Win32AccessibilityConstants.PropertyIsContentElement => node.Role is Win32AccessibleRole.Button or Win32AccessibleRole.TreeItem or
                    Win32AccessibleRole.Edit or Win32AccessibleRole.Document or Win32AccessibleRole.Text or Win32AccessibleRole.CheckBox or
                    Win32AccessibleRole.RadioButton or Win32AccessibleRole.ListItem or Win32AccessibleRole.ComboBoxItem,
                Win32AccessibilityConstants.PropertySelectionItemIsSelected when Win32AccessibilitySession.IsSelectionItem(node.Role) => node.Selected,
                Win32AccessibilityConstants.PropertyExpandCollapseState when node.Expanded.HasValue => node.Expanded.Value ? 1 : 0,
                Win32AccessibilityConstants.PropertyLiveSetting when Session.Snapshot.StatusId == Id => Win32AccessibilityConstants.LiveSettingPolite,
                _ => null
            };
            return Win32AccessibilityConstants.S_OK;
        }
        catch (COMException error) { return error.HResult; }
    }

    int IRawElementProviderSimpleNative.get_HostRawElementProvider(out IRawElementProviderSimpleNative? provider)
    {
        provider = null;
        try
        {
            Session.VerifySnapshotAccess();
            if (Id != 1) return Win32AccessibilityConstants.S_OK;
            return Win32AccessibilityNativeMethods.UiaHostProviderFromHwnd(Session.Handle, out provider);
        }
        catch (COMException error) { return error.HResult; }
    }

    int IRawElementProviderFragmentNative.Navigate(int direction, out IRawElementProviderFragmentNative? provider)
    {
        provider = null;
        try
        {
            Win32AccessibleNode node = RequireNode();
            Win32AccessibleSnapshot snapshot = Session.Snapshot;
            int target = direction switch
            {
                Win32AccessibilityConstants.NavigateParent => node.ParentId,
                Win32AccessibilityConstants.NavigateFirstChild => node.Children.Count == 0 ? 0 : node.Children[0],
                Win32AccessibilityConstants.NavigateLastChild => node.Children.Count == 0 ? 0 : node.Children[^1],
                Win32AccessibilityConstants.NavigateNextSibling or Win32AccessibilityConstants.NavigatePreviousSibling => GetSibling(snapshot, node, direction),
                _ => 0
            };
            if (target != 0 && snapshot.Nodes.ContainsKey(target)) provider = Session.Element(target);
            return Win32AccessibilityConstants.S_OK;
        }
        catch (COMException error) { return error.HResult; }
    }

    int IRawElementProviderFragmentNative.GetRuntimeId(out int[]? runtimeId)
    {
        runtimeId = null;
        try
        {
            _ = RequireNode();
            if (Id != 1) runtimeId = [Win32AccessibilityConstants.AppendRuntimeId, Id];
            return Win32AccessibilityConstants.S_OK;
        }
        catch (COMException error) { return error.HResult; }
    }

    int IRawElementProviderFragmentNative.get_BoundingRectangle(out UiaRect bounds)
    {
        bounds = default;
        try
        {
            LogicalBounds screen = Session.ToScreen(RequireNode().Bounds);
            bounds = new UiaRect(screen.X, screen.Y, screen.Width, screen.Height);
            return Win32AccessibilityConstants.S_OK;
        }
        catch (COMException error) { return error.HResult; }
    }

    int IRawElementProviderFragmentNative.GetEmbeddedFragmentRoots(out object[]? roots)
    {
        roots = null;
        try { Session.VerifySnapshotAccess(); return Win32AccessibilityConstants.S_OK; }
        catch (COMException error) { return error.HResult; }
    }

    int IRawElementProviderFragmentNative.SetFocus() => Act(Win32AccessibleAction.Focus);

    int IRawElementProviderFragmentNative.get_FragmentRoot(out IRawElementProviderFragmentRootNative? root)
    {
        root = null;
        try { Session.VerifySnapshotAccess(); root = Session.Root; return Win32AccessibilityConstants.S_OK; }
        catch (COMException error) { return error.HResult; }
    }

    int IInvokeProviderNative.Invoke() => Act(Win32AccessibleAction.Invoke);

    int ISelectionProviderNative.GetSelection(out object[]? selection)
    {
        selection = null;
        try
        {
            Win32AccessibleNode tree = RequireNode();
            if (tree.Role is not (Win32AccessibleRole.Tree or Win32AccessibleRole.RadioGroup or Win32AccessibleRole.List or Win32AccessibleRole.ComboBox or Win32AccessibleRole.DropDownList)) return Win32AccessibilityConstants.E_NOTIMPL;
            int[] selected = tree.Role == Win32AccessibleRole.Tree
                ? [FindSelectedDescendant(Session.Snapshot, tree)]
                : tree.Children.Where(id => Session.Snapshot.Nodes.TryGetValue(id, out Win32AccessibleNode? child) && child.Selected).ToArray();
            if (selected.Length != 0) selection = selected.Where(id => id != 0).Select(id => (object)Session.Element(id)).ToArray();
            return Win32AccessibilityConstants.S_OK;
        }
        catch (COMException error) { return error.HResult; }
    }

    int ISelectionProviderNative.get_CanSelectMultiple(out bool value)
    { value = false; try { Win32AccessibleNode node = RequireNode(); if (node.Role is not (Win32AccessibleRole.Tree or Win32AccessibleRole.RadioGroup or Win32AccessibleRole.List or Win32AccessibleRole.ComboBox or Win32AccessibleRole.DropDownList)) return Win32AccessibilityConstants.E_NOTIMPL; value = node.CanSelectMultiple; return Win32AccessibilityConstants.S_OK; } catch (COMException error) { return error.HResult; } }
    int ISelectionProviderNative.get_IsSelectionRequired(out bool value)
    { value = false; try { Win32AccessibleNode node = RequireNode(); if (node.Role is not (Win32AccessibleRole.Tree or Win32AccessibleRole.RadioGroup or Win32AccessibleRole.List or Win32AccessibleRole.ComboBox or Win32AccessibleRole.DropDownList)) return Win32AccessibilityConstants.E_NOTIMPL; value = node.IsSelectionRequired; return Win32AccessibilityConstants.S_OK; } catch (COMException error) { return error.HResult; } }

    int ISelectionItemProviderNative.Select() => Act(Win32AccessibleAction.SelectItem);
    int ISelectionItemProviderNative.AddToSelection() => Act(Win32AccessibleAction.AddToSelection);
    int ISelectionItemProviderNative.RemoveFromSelection() => Act(Win32AccessibleAction.RemoveFromSelection);
    int ISelectionItemProviderNative.get_IsSelected(out bool value)
    {
        try { value = RequireNode().Selected; return Win32AccessibilityConstants.S_OK; }
        catch (COMException error) { value = false; return error.HResult; }
    }
    int ISelectionItemProviderNative.get_SelectionContainer(out IRawElementProviderSimpleNative? container)
    {
        container = null;
        try
        {
            Win32AccessibleSnapshot snapshot = Session.Snapshot;
            int parentId = RequireNode().ParentId;
            while (parentId != 0 && snapshot.Nodes.TryGetValue(parentId, out Win32AccessibleNode? parent))
            {
                if (parent.Role is Win32AccessibleRole.Tree or Win32AccessibleRole.RadioGroup or Win32AccessibleRole.List or
                    Win32AccessibleRole.ComboBox or Win32AccessibleRole.DropDownList)
                { container = Session.Element(parent.Id); return Win32AccessibilityConstants.S_OK; }
                parentId = parent.ParentId;
            }
            return Win32AccessibilityConstants.E_FAIL;
        }
        catch (COMException error) { return error.HResult; }
    }

    int IExpandCollapseProviderNative.Expand() => Act(Win32AccessibleAction.Expand);
    int IExpandCollapseProviderNative.Collapse() => Act(Win32AccessibleAction.Collapse);
    int IExpandCollapseProviderNative.get_ExpandCollapseState(out int state)
    {
        try { state = RequireNode().Expanded == true ? 1 : RequireNode().Expanded == false ? 0 : 3; return Win32AccessibilityConstants.S_OK; }
        catch (COMException error) { state = 3; return error.HResult; }
    }
    int IToggleProviderNative.Toggle() => Act(Win32AccessibleAction.Toggle);
    int IToggleProviderNative.get_ToggleState(out int state)
    {
        try { Win32AccessibleNode node = RequireNode(); if (node.Role != Win32AccessibleRole.CheckBox) { state = 2; return Win32AccessibilityConstants.E_NOTIMPL; } state = node.ToggleState ?? 0; return Win32AccessibilityConstants.S_OK; }
        catch (COMException error) { state = 2; return error.HResult; }
    }

    private int Unsupported()
    {
        try { Session.VerifyAccess(); return Win32AccessibilityConstants.E_NOTIMPL; }
        catch (COMException error) { return error.HResult; }
    }

    private int Act(Win32AccessibleAction action)
    {
        try
        {
            Win32AccessibleNode node = RequireNode();
            return Session.Act(Id, action, Session.Snapshot.DocumentGeneration, node.Text?.Revision ?? 0)
                ? Win32AccessibilityConstants.S_OK : Win32AccessibilityConstants.UiaEElementNotEnabled;
        }
        catch (COMException error) { return error.HResult; }
    }

    private static int FindSelectedDescendant(Win32AccessibleSnapshot snapshot, Win32AccessibleNode parent)
    {
        foreach (int childId in parent.Children)
        {
            if (!snapshot.Nodes.TryGetValue(childId, out Win32AccessibleNode? child)) continue;
            if (child.Role == Win32AccessibleRole.TreeItem && child.Selected) return child.Id;
            int selected = FindSelectedDescendant(snapshot, child);
            if (selected != 0) return selected;
        }
        return 0;
    }

    private static int ControlType(Win32AccessibleRole role) => role switch
    {
        Win32AccessibleRole.Window => Win32AccessibilityConstants.ControlTypeWindow,
        Win32AccessibleRole.ToolBar => Win32AccessibilityConstants.ControlTypeToolBar,
        Win32AccessibleRole.Button => Win32AccessibilityConstants.ControlTypeButton,
        Win32AccessibleRole.Tree => Win32AccessibilityConstants.ControlTypeTree,
        Win32AccessibleRole.TreeItem => Win32AccessibilityConstants.ControlTypeTreeItem,
        Win32AccessibleRole.Edit => Win32AccessibilityConstants.ControlTypeEdit,
        Win32AccessibleRole.Document => Win32AccessibilityConstants.ControlTypeDocument,
        Win32AccessibleRole.Text => Win32AccessibilityConstants.ControlTypeText,
        Win32AccessibleRole.CheckBox => Win32AccessibilityConstants.ControlTypeCheckBox,
        Win32AccessibleRole.RadioGroup => Win32AccessibilityConstants.ControlTypeGroup,
        Win32AccessibleRole.RadioButton => Win32AccessibilityConstants.ControlTypeRadioButton,
        Win32AccessibleRole.List => Win32AccessibilityConstants.ControlTypeList,
        Win32AccessibleRole.ListItem => Win32AccessibilityConstants.ControlTypeListItem,
        Win32AccessibleRole.ComboBox or Win32AccessibleRole.DropDownList => Win32AccessibilityConstants.ControlTypeComboBox,
        Win32AccessibleRole.ComboBoxItem => Win32AccessibilityConstants.ControlTypeListItem,
        _ => Win32AccessibilityConstants.ControlTypeText
    };

    private static int GetSibling(Win32AccessibleSnapshot snapshot, Win32AccessibleNode node, int direction)
    {
        if (!snapshot.Nodes.TryGetValue(node.ParentId, out Win32AccessibleNode? parent)) return 0;
        int index = -1;
        for (int childIndex = 0; childIndex < parent.Children.Count; childIndex++)
            if (parent.Children[childIndex] == node.Id) { index = childIndex; break; }
        if (index < 0) return 0;
        int sibling = direction == Win32AccessibilityConstants.NavigateNextSibling ? index + 1 : index - 1;
        return sibling >= 0 && sibling < parent.Children.Count ? parent.Children[sibling] : 0;
    }

    internal Win32AccessibilityElement? HitTest(Win32AccessibleSnapshot snapshot, Win32AccessibleNode parent, double x, double y)
    {
        if (parent.Id == 1)
        {
            foreach (Win32AccessibleNode option in snapshot.Nodes.Values)
            {
                if (option.Role == Win32AccessibleRole.ComboBoxItem && !option.IsOffscreen && ContainsHitPoint(option, x, y))
                    return Session.Element(option.Id);
            }
        }
        if (snapshot.HitOrder is { Count: > 0 } hitOrder)
        {
            foreach (Win32AccessibleHit hit in hitOrder)
            {
                if (!snapshot.Nodes.TryGetValue(hit.Id, out Win32AccessibleNode? node) || node.IsOffscreen ||
                    !hit.Bounds.Contains(x, y)) continue;
                return Session.Element(hit.Id);
            }
            return null;
        }

        bool canVisitChildren = parent.Role != Win32AccessibleRole.TreeItem || parent.Expanded != false;
        if (canVisitChildren)
        {
            for (int index = parent.Children.Count - 1; index >= 0; index--)
            {
                if (!snapshot.Nodes.TryGetValue(parent.Children[index], out Win32AccessibleNode? child)) continue;
                bool nestedTreeItem = child.Role == Win32AccessibleRole.TreeItem &&
                    parent.Role is Win32AccessibleRole.Tree or Win32AccessibleRole.TreeItem;
                bool syntheticGroup = child.Role is Win32AccessibleRole.ToolBar or Win32AccessibleRole.RadioGroup;
                if (nestedTreeItem || syntheticGroup)
                {
                    // Tree descendants and synthetic groups can extend beyond their parent's hit area.
                    if (HitTest(snapshot, child, x, y) is { } nestedHit) return nestedHit;
                    continue;
                }
                bool containsPoint = ContainsHitPoint(child, x, y);
                if (child.IsOffscreen || !containsPoint) continue;
                if (HitTest(snapshot, child, x, y) is { } deeper) return deeper;
                return Session.Element(child.Id);
            }
        }
        bool inParent = ContainsHitPoint(parent, x, y);
        return parent.Id == 1 || parent.IsOffscreen || !inParent ? null : Session.Element(parent.Id);
    }

    private static bool ContainsHitPoint(Win32AccessibleNode node, double x, double y)
    {
        return (node.HitBounds ?? node.Bounds).Contains(x, y);
    }
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class Win32AccessibilityRoot(Win32AccessibilitySession session) : Win32AccessibilityElement(session, 1),
    IRawElementProviderFragmentRootNative
{
    int IRawElementProviderFragmentRootNative.ElementProviderFromPoint(double x, double y, out IRawElementProviderFragmentNative? provider)
    {
        provider = null;
        try
        {
            Session.VerifySnapshotAccess();
            (double contentX, double contentY) = Session.ToContent(x, y);
            Win32AccessibleSnapshot snapshot = Session.Snapshot;
            if (!snapshot.Nodes.TryGetValue(1, out Win32AccessibleNode? root)) return Win32AccessibilityConstants.UiaEElementNotAvailable;
            provider = HitTest(snapshot, root, contentX, contentY) ?? Session.Root;
            return Win32AccessibilityConstants.S_OK;
        }
        catch (COMException error) { return error.HResult; }
    }

    int IRawElementProviderFragmentRootNative.GetFocus(out IRawElementProviderFragmentNative? provider)
    {
        provider = null;
        try
        {
            int id = Session.Snapshot.FocusedId;
            if (id != 0 && Session.Snapshot.Nodes.ContainsKey(id)) provider = Session.Element(id);
            return Win32AccessibilityConstants.S_OK;
        }
        catch (COMException error) { return error.HResult; }
    }
}
