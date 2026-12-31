using System.Xml.Linq;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class RepositoryStructureTests
{
    private static readonly string[] ExpectedProjects =
    [
        "src/Gubb.Contracts/Gubb.Contracts.csproj",
        "src/Gubb/Gubb.csproj",
        "src/Gubb.Html/Gubb.Html.csproj",
        "src/Gubb.Qt/Gubb.Qt.csproj",
        "src/Gubb.Assets/Gubb.Assets.csproj",
        "src/Gubb.Hosting/Gubb.Hosting.csproj",
        "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj",
        "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj",
        "src/Gubb.Hosting.X11/Gubb.Hosting.X11.csproj",
        "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj",
        "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj",
        "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj",
        "src/Gubb.Settings/Gubb.Settings.csproj",
        "src/Gubb.Platform.Win32/Gubb.Platform.Win32.csproj",
        "src/Gubb.Platform.Wayland/Gubb.Platform.Wayland.csproj",
        "src/Gubb.Platform.X11/Gubb.Platform.X11.csproj",
        "src/Gubb.Rendering.Vulkan/Gubb.Rendering.Vulkan.csproj",
        "src/Gubb.Rendering.Text/Gubb.Rendering.Text.csproj",
        "src/Gubb.Rendering.Cpu/Gubb.Rendering.Cpu.csproj",
        "src/Gubb.Rendering.Gpu/Gubb.Rendering.Gpu.csproj",
        "src/Gubb.UiPilot/Gubb.UiPilot.csproj",
        "tools/Gubb.Build/Gubb.Build.csproj",
        "tools/Gubb.Qt.Compiler/Gubb.Qt.Compiler.csproj",
        "tools/Gubb.Designer/Gubb.Designer.csproj",
        "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj",
        "tools/Gubb.WinFormsReference/Gubb.WinFormsReference.csproj",
        "tools/Gubb.Performance/Gubb.Performance.csproj",
        "tools/Gubb.UiPilot.Runner/Gubb.UiPilot.Runner.csproj",
        "tools/Gubb.Demos/Gubb.Demos.csproj",
        "samples/Gubb.Playground.Win32/Gubb.Playground.Win32.csproj",
        "samples/Gubb.Playground.Wayland/Gubb.Playground.Wayland.csproj",
        "samples/Gubb.Counter.Win32/Gubb.Counter.Win32.csproj",
        "samples/Gubb.Counter.Wayland/Gubb.Counter.Wayland.csproj",
        "samples/Gubb.CustomControls/Gubb.CustomControls.csproj",
        "samples/Gubb.HelloWorld/Gubb.HelloWorld.csproj",
        "samples/Gubb.Settings.Sample/Gubb.Settings.Sample.csproj",
        "samples/ShippingBilling.Binding/ShippingBilling.Binding.csproj",
        "samples/QuoteForm.CSharp/Gubb.QuoteForm.CSharp.csproj",
        "samples/QuoteForm.Direct/Gubb.QuoteForm.Direct.csproj",
        "samples/QuoteForm.Mvc/Gubb.QuoteForm.Mvc.csproj",
        "samples/QuoteForm.Mvvm/Gubb.QuoteForm.Mvvm.csproj",
        "samples/QuoteForm.Qt/Gubb.QuoteForm.Qt.csproj",
        "samples/ShippingBilling.Qt/Gubb.ShippingBilling.Qt.csproj",
        "samples/PictureChooser.Qt/Gubb.PictureChooser.Qt.csproj",
        "samples/SearchField.Library/Gubb.SearchField.csproj",
        "samples/SearchField.Consumer/Gubb.SearchField.Consumer.csproj",
        "tests/Gubb.Tests/Gubb.Tests.csproj",
        "tests/Gubb.Html.Conformance/Gubb.Html.Conformance.csproj",
        "tests/Gubb.Assets.Tests/Gubb.Assets.Tests.csproj",
        "tests/Gubb.Performance.Tests/Gubb.Performance.Tests.csproj",
        "tests/Gubb.PlatformHarness/Gubb.PlatformHarness.csproj",
        "tests/Gubb.Project.Tests/Gubb.Project.Tests.csproj",
        "tests/Gubb.Proofs.Win32/Gubb.Proofs.Win32.csproj",
        "tests/Gubb.Proofs.Wayland/Gubb.Proofs.Wayland.csproj",
        "samples/Calculator/Gubb.Calculator.csproj",
        "samples/Calculator.Qt/Gubb.Calculator.Qt.csproj",
        "samples/Calculator.Xaml/Gubb.Calculator.Xaml.csproj",
        "samples/LiveDashboard/Gubb.LiveDashboard.csproj",
        "samples/JobsDesk/Gubb.JobsDesk.csproj",
        "samples/JobsDesk.Qt/Gubb.JobsDesk.Qt.csproj",
        "samples/Junction/Gubb.Junction.csproj",
        "samples/Paint/Gubb.Paint.csproj",
        "samples/ProjectWorkbench/Gubb.ProjectWorkbench.csproj",
        "samples/Contacts/Gubb.Contacts.csproj",
        "samples/XAMpLes/JobsDesk/Gubb.JobsDesk.Xaml.csproj",
        "samples/XAMpLes/LiveDashboard/Gubb.LiveDashboard.Xaml.csproj"
    ];

    // These projects are independent templates, packaging entry points or standalone tools, not solution members.
    private static readonly HashSet<string> IndependentProjects = new(StringComparer.OrdinalIgnoreCase)
    {
        "samples/Gubb.Starter/Gubb.Starter.csproj",
        "samples/Gubb.Starter.TwoForm/Gubb.Starter.TwoForm.csproj",
        "tools/Gubb.Packaging.FormCompiler/Gubb.Packaging.FormCompiler.csproj",
        "tools/Gubb.Packaging.UiPilot.Windows/Gubb.Packaging.UiPilot.Windows.csproj",
        "tools/Gubb.Packaging.Linux/Gubb.Packaging.Linux.csproj",
        "tools/Gubb.Packaging.Windows/Gubb.Packaging.Windows.csproj",
        "samples/BackgroundWork.Consumer/Gubb.BackgroundWork.Consumer.csproj",
        "samples/LogExplorer/Gubb.LogExplorer.csproj",
        "samples/UiPilot.Examples/Gubb.UiPilot.Examples.csproj",
        "samples/Preferences/Gubb.Preferences.csproj",
        "samples/Gallery/Gubb.Gallery.csproj",
        "tools/Gubb.VisualStudio/Gubb.VisualStudio.csproj",
        "tools/Gubb.VmRunner/Gubb.VmRunner.csproj"
    };

    private static readonly IReadOnlyDictionary<string, string[]> AllowedReferences =
        new Dictionary<string, string[]>
        {
            ["src/Gubb.Contracts/Gubb.Contracts.csproj"] = [],
            ["src/Gubb/Gubb.csproj"] = ["src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Assets/Gubb.Assets.csproj"],
            ["src/Gubb.Html/Gubb.Html.csproj"] = ["src/Gubb/Gubb.csproj"],
            ["src/Gubb.Qt/Gubb.Qt.csproj"] = ["src/Gubb.Html/Gubb.Html.csproj"],
            ["src/Gubb.Assets/Gubb.Assets.csproj"] = ["src/Gubb.Contracts/Gubb.Contracts.csproj"],
            ["src/Gubb.Hosting/Gubb.Hosting.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj"],
            ["src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj"] = ["src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Platform.Win32/Gubb.Platform.Win32.csproj", "src/Gubb.Rendering.Text/Gubb.Rendering.Text.csproj", "src/Gubb.Rendering.Cpu/Gubb.Rendering.Cpu.csproj", "src/Gubb.Rendering.Gpu/Gubb.Rendering.Gpu.csproj"],
            ["src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj"] = ["src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Platform.Wayland/Gubb.Platform.Wayland.csproj", "src/Gubb.Rendering.Cpu/Gubb.Rendering.Cpu.csproj", "src/Gubb.Rendering.Gpu/Gubb.Rendering.Gpu.csproj"],
            ["src/Gubb.Hosting.X11/Gubb.Hosting.X11.csproj"] = ["src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Platform.X11/Gubb.Platform.X11.csproj", "src/Gubb.Rendering.Cpu/Gubb.Rendering.Cpu.csproj", "src/Gubb.Rendering.Gpu/Gubb.Rendering.Gpu.csproj"],
            ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj"] = ["src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj"],
            ["src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"] = ["src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj", "src/Gubb.Hosting.X11/Gubb.Hosting.X11.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj"],
            ["src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj"] = ["src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Rendering.Vulkan/Gubb.Rendering.Vulkan.csproj"],
            ["src/Gubb.Settings/Gubb.Settings.csproj"] = [],
            ["src/Gubb.Platform.Win32/Gubb.Platform.Win32.csproj"] = [],
            ["src/Gubb.Platform.Wayland/Gubb.Platform.Wayland.csproj"] = [],
            ["src/Gubb.Platform.X11/Gubb.Platform.X11.csproj"] = [],
            ["src/Gubb.Rendering.Vulkan/Gubb.Rendering.Vulkan.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Rendering.Text/Gubb.Rendering.Text.csproj"],
            ["src/Gubb.Rendering.Text/Gubb.Rendering.Text.csproj"] = ["src/Gubb/Gubb.csproj"],
            ["src/Gubb.Rendering.Cpu/Gubb.Rendering.Cpu.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Rendering.Text/Gubb.Rendering.Text.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj"],
            ["src/Gubb.Rendering.Gpu/Gubb.Rendering.Gpu.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Rendering.Text/Gubb.Rendering.Text.csproj"],
            ["src/Gubb.UiPilot/Gubb.UiPilot.csproj"] = ["src/Gubb.Contracts/Gubb.Contracts.csproj"],
            ["tools/Gubb.Build/Gubb.Build.csproj"] = ["src/Gubb.Html/Gubb.Html.csproj"],
            ["tools/Gubb.Qt.Compiler/Gubb.Qt.Compiler.csproj"] = ["src/Gubb.Qt/Gubb.Qt.csproj"],
            ["tools/Gubb.Designer/Gubb.Designer.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Html/Gubb.Html.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj"],
            ["tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj"] = [],
            ["tools/Gubb.WinFormsReference/Gubb.WinFormsReference.csproj"] = [],
            ["tools/Gubb.Performance/Gubb.Performance.csproj"] = [],
            ["tools/Gubb.UiPilot.Runner/Gubb.UiPilot.Runner.csproj"] = ["tools/Gubb.Performance/Gubb.Performance.csproj", "src/Gubb.UiPilot/Gubb.UiPilot.csproj", "src/Gubb.Html/Gubb.Html.csproj", "src/Gubb.Assets/Gubb.Assets.csproj"],
            ["tools/Gubb.Demos/Gubb.Demos.csproj"] = ["src/Gubb.UiPilot/Gubb.UiPilot.csproj"],
            ["samples/Gubb.Playground.Win32/Gubb.Playground.Win32.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Html/Gubb.Html.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj", "src/Gubb.Assets/Gubb.Assets.csproj", "src/Gubb.Platform.Win32/Gubb.Platform.Win32.csproj", "src/Gubb.Rendering.Vulkan/Gubb.Rendering.Vulkan.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj"],
            ["samples/Gubb.Playground.Wayland/Gubb.Playground.Wayland.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Html/Gubb.Html.csproj", "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Rendering.Vulkan/Gubb.Rendering.Vulkan.csproj", "src/Gubb.Platform.Wayland/Gubb.Platform.Wayland.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/Gubb.Counter.Win32/Gubb.Counter.Win32.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj"],
            ["samples/Gubb.Counter.Wayland/Gubb.Counter.Wayland.csproj"] = ["src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/Gubb.CustomControls/Gubb.CustomControls.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Build/Gubb.Build.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj"],
            ["samples/Gubb.HelloWorld/Gubb.HelloWorld.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/ShippingBilling.Binding/ShippingBilling.Binding.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj"],
            ["samples/QuoteForm.CSharp/Gubb.QuoteForm.CSharp.csproj"] = ["tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/Contacts/Gubb.Contacts.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj"],
            ["samples/QuoteForm.Direct/Gubb.QuoteForm.Direct.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/QuoteForm.Mvc/Gubb.QuoteForm.Mvc.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/QuoteForm.Mvvm/Gubb.QuoteForm.Mvvm.csproj"] = ["tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/QuoteForm.Qt/Gubb.QuoteForm.Qt.csproj"] = ["tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Qt.Compiler/Gubb.Qt.Compiler.csproj"],
            ["samples/ShippingBilling.Qt/Gubb.ShippingBilling.Qt.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Qt.Compiler/Gubb.Qt.Compiler.csproj"],
            ["samples/PictureChooser.Qt/Gubb.PictureChooser.Qt.csproj"] = ["tools/Gubb.Qt.Compiler/Gubb.Qt.Compiler.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/SearchField.Library/Gubb.SearchField.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Build/Gubb.Build.csproj"],
            ["samples/SearchField.Consumer/Gubb.SearchField.Consumer.csproj"] = ["samples/SearchField.Library/Gubb.SearchField.csproj", "samples/Gubb.CustomControls/Gubb.CustomControls.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Build/Gubb.Build.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj"],
            ["samples/Gubb.Settings.Sample/Gubb.Settings.Sample.csproj"] = ["src/Gubb.Settings/Gubb.Settings.csproj"],
            ["samples/XAMpLes/JobsDesk/Gubb.JobsDesk.Xaml.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj", "tools/Gubb.Build/Gubb.Build.csproj"],
            ["samples/XAMpLes/LiveDashboard/Gubb.LiveDashboard.Xaml.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "tools/Gubb.Build/Gubb.Build.csproj"],
            ["tests/Gubb.Tests/Gubb.Tests.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Settings/Gubb.Settings.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj"],
            ["tests/Gubb.Html.Conformance/Gubb.Html.Conformance.csproj"] = ["src/Gubb.Html/Gubb.Html.csproj", "src/Gubb/Gubb.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj"],
            ["tests/Gubb.Assets.Tests/Gubb.Assets.Tests.csproj"] = ["src/Gubb.Assets/Gubb.Assets.csproj"],
            ["tests/Gubb.Performance.Tests/Gubb.Performance.Tests.csproj"] = ["tools/Gubb.Performance/Gubb.Performance.csproj"],
            ["tests/Gubb.PlatformHarness/Gubb.PlatformHarness.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Contracts/Gubb.Contracts.csproj", "src/Gubb.Platform.Win32/Gubb.Platform.Win32.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.UiPilot/Gubb.UiPilot.csproj"],
            ["tests/Gubb.Project.Tests/Gubb.Project.Tests.csproj"] = ["src/Gubb.Qt/Gubb.Qt.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Settings/Gubb.Settings.csproj", "src/Gubb.UiPilot/Gubb.UiPilot.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj", "src/Gubb.Platform.Win32/Gubb.Platform.Win32.csproj", "src/Gubb.Platform.Wayland/Gubb.Platform.Wayland.csproj", "src/Gubb.Rendering.Vulkan/Gubb.Rendering.Vulkan.csproj", "src/Gubb.Rendering.Text/Gubb.Rendering.Text.csproj", "src/Gubb.Rendering.Cpu/Gubb.Rendering.Cpu.csproj", "tools/Gubb.Build/Gubb.Build.csproj", "tools/Gubb.Designer/Gubb.Designer.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj", "tools/Gubb.UiPilot.Runner/Gubb.UiPilot.Runner.csproj", "samples/Gubb.Playground.Win32/Gubb.Playground.Win32.csproj", "samples/Gubb.Playground.Wayland/Gubb.Playground.Wayland.csproj", "samples/Gubb.Settings.Sample/Gubb.Settings.Sample.csproj", "samples/LiveDashboard/Gubb.LiveDashboard.csproj", "samples/Paint/Gubb.Paint.csproj", "samples/Junction/Gubb.Junction.csproj", "samples/Calculator/Gubb.Calculator.csproj", "samples/Calculator.Qt/Gubb.Calculator.Qt.csproj", "samples/Calculator.Xaml/Gubb.Calculator.Xaml.csproj", "samples/JobsDesk/Gubb.JobsDesk.csproj", "samples/JobsDesk.Qt/Gubb.JobsDesk.Qt.csproj", "samples/XAMpLes/JobsDesk/Gubb.JobsDesk.Xaml.csproj", "samples/ProjectWorkbench/Gubb.ProjectWorkbench.csproj", "samples/Gubb.Counter.Win32/Gubb.Counter.Win32.csproj", "samples/QuoteForm.CSharp/Gubb.QuoteForm.CSharp.csproj", "samples/QuoteForm.Direct/Gubb.QuoteForm.Direct.csproj", "samples/QuoteForm.Mvc/Gubb.QuoteForm.Mvc.csproj", "samples/QuoteForm.Mvvm/Gubb.QuoteForm.Mvvm.csproj", "samples/QuoteForm.Qt/Gubb.QuoteForm.Qt.csproj", "samples/PictureChooser.Qt/Gubb.PictureChooser.Qt.csproj", "samples/ShippingBilling.Qt/Gubb.ShippingBilling.Qt.csproj", "samples/SearchField.Consumer/Gubb.SearchField.Consumer.csproj", "samples/Gubb.CustomControls/Gubb.CustomControls.csproj"],
            ["tests/Gubb.Proofs.Win32/Gubb.Proofs.Win32.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj", "src/Gubb.Assets/Gubb.Assets.csproj", "src/Gubb.Rendering.Vulkan/Gubb.Rendering.Vulkan.csproj"],
            ["tests/Gubb.Proofs.Wayland/Gubb.Proofs.Wayland.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj", "src/Gubb.Assets/Gubb.Assets.csproj", "src/Gubb.Rendering.Vulkan/Gubb.Rendering.Vulkan.csproj"],
            ["samples/Calculator/Gubb.Calculator.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/Calculator.Qt/Gubb.Calculator.Qt.csproj"] = ["tools/Gubb.Qt.Compiler/Gubb.Qt.Compiler.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/Calculator.Xaml/Gubb.Calculator.Xaml.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"],
            ["samples/LiveDashboard/Gubb.LiveDashboard.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj"],
            ["samples/JobsDesk/Gubb.JobsDesk.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj"],
            ["samples/JobsDesk.Qt/Gubb.JobsDesk.Qt.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj", "tools/Gubb.Qt.Compiler/Gubb.Qt.Compiler.csproj", "tools/Gubb.Build/Gubb.Build.csproj"],
            ["samples/Junction/Gubb.Junction.csproj"] = ["src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj", "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj", "tools/Gubb.Build/Gubb.Build.csproj"],
            ["samples/Paint/Gubb.Paint.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj"],
            ["samples/ProjectWorkbench/Gubb.ProjectWorkbench.csproj"] = ["src/Gubb/Gubb.csproj", "src/Gubb.Hosting/Gubb.Hosting.csproj", "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj", "src/Gubb.Hosting.Wayland/Gubb.Hosting.Wayland.csproj", "src/Gubb.Hosting.Vulkan/Gubb.Hosting.Vulkan.csproj", "src/Gubb.Settings/Gubb.Settings.csproj"]
        };

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Gubb.slnx")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate Gubb.slnx.");
        }
    }

    [Test]
    public void SolutionContainsEveryProjectUnderTheProjectRoots()
    {
        var root = RepositoryRoot;
        var excludedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".agents", "artifacts", "bin", "obj"
        };
        var discovered = new[] { "src", "tools", "samples", "tests" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.csproj", SearchOption.AllDirectories))
            .Where(path => !Path.GetRelativePath(root, path)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(excludedDirectories.Contains))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !IndependentProjects.Contains(path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        var expected = ExpectedProjects.Order(StringComparer.Ordinal).ToArray();

        Assert.That(discovered, Is.EqualTo(expected));

        var solution = XDocument.Load(Path.Combine(root, "Gubb.slnx"));
        var listed = solution.Descendants("Project")
            .Select(project => (string?)project.Attribute("Path"))
            .Where(path => path is not null)
            .Select(path => path!.Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.That(listed, Is.EqualTo(expected));
    }

    [Test]
    public void ProjectReferencesMatchTheDeclaredLayerBoundariesAndHaveNoCycles()
    {
        var root = RepositoryRoot;
        var graph = ExpectedProjects.ToDictionary(path => path, path => ReadReferences(root, path));

        var sourceFormProjects = new Dictionary<string, string>
        {
            ["samples/Gubb.CustomControls/Gubb.CustomControls.csproj"] = "../Shared/Gubb.SourceForms.targets",
            ["samples/SearchField.Consumer/Gubb.SearchField.Consumer.csproj"] = "../Shared/Gubb.SourceForms.targets",
            ["samples/SearchField.Library/Gubb.SearchField.csproj"] = "../Shared/Gubb.SourceForms.targets",
            ["samples/JobsDesk.Qt/Gubb.JobsDesk.Qt.csproj"] = "../Shared/Gubb.SourceForms.targets",
            ["samples/Junction/Gubb.Junction.csproj"] = "../Shared/Gubb.SourceForms.targets",
            ["samples/XAMpLes/JobsDesk/Gubb.JobsDesk.Xaml.csproj"] = "../../Shared/Gubb.SourceForms.targets",
            ["samples/XAMpLes/LiveDashboard/Gubb.LiveDashboard.Xaml.csproj"] = "../../Shared/Gubb.SourceForms.targets"
        };
        foreach (var (project, expectedImport) in sourceFormProjects)
        {
            string projectPath = Path.Combine(root, project.Replace('/', Path.DirectorySeparatorChar));
            var projectDocument = XDocument.Load(projectPath);
            var importedTargets = projectDocument.Descendants("Import")
                .Select(import => (string?)import.Attribute("Project"))
                .ToArray();
            Assert.That(importedTargets,
                Does.Contain(expectedImport),
                $"{project} must import Gubb.SourceForms.targets for its source form build reference.");
        }

        string importedTargetsPath = Path.Combine(root, "samples", "Shared", "Gubb.SourceForms.targets");
        Assert.That(File.Exists(importedTargetsPath), Is.True, "The shared source form targets file is missing.");
        var importedReferences = XDocument.Load(importedTargetsPath).Descendants("ProjectReference")
            .Select(reference => (string?)reference.Attribute("Include"))
            .Select(include => include ?? throw new InvalidDataException("An imported ProjectReference has no Include."))
            .ToArray();
        const string repositoryRootPrefix = "$(GubbSourceRepositoryRoot)";
        string[] expectedImportedReferences = ["$(GubbSourceRepositoryRoot)tools/Gubb.Build/Gubb.Build.csproj"];
        Assert.That(importedReferences,
            Is.EqualTo(expectedImportedReferences),
            "The shared source form targets must reference only Gubb.Build.");
        string[] resolvedImportedReferences = importedReferences
            .Select(include => Path.GetFullPath(Path.Combine(root, include[repositoryRootPrefix.Length..])))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .ToArray();
        foreach (string project in sourceFormProjects.Keys)
        {
            graph[project] = graph[project].Concat(resolvedImportedReferences).ToArray();
        }

        foreach (var (project, references) in graph)
        {
            Assert.That(references.Order(StringComparer.Ordinal), Is.EqualTo(AllowedReferences[project].Order(StringComparer.Ordinal)), project);
        }

        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var project in graph.Keys)
        {
            Visit(project);
        }

        void Visit(string project)
        {
            Assert.That(visiting.Add(project), Is.True, $"Reference cycle reaches {project}.");
            if (visited.Add(project))
            {
                if (!graph.TryGetValue(project, out var references))
                {
                    Assert.That(IndependentProjects.Contains(project), Is.True, $"Unexpected project reference {project}.");
                    references = ReadReferences(root, project);
                }

                foreach (var reference in references)
                {
                    Visit(reference);
                }
            }

            visiting.Remove(project);
        }
    }

    [Test]
    public void SharedAndPlatformTargetFrameworksAreExplicit()
    {
        var root = RepositoryRoot;
        var shared = XDocument.Load(Path.Combine(root, "Directory.Build.props"));
        Assert.That(shared.Descendants("TargetFramework").Single().Value, Is.EqualTo("net10.0"));

        foreach (var path in ExpectedProjects)
        {
            var project = XDocument.Load(Path.Combine(root, path));
            var targetFrameworks = project.Descendants("TargetFramework").ToArray();
            var localFrameworks = targetFrameworks
                .Select(targetFramework => targetFramework.Value)
                .Where(value => !string.IsNullOrEmpty(value))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            var expectedFrameworks = path == "tools/Gubb.Notifications.Generator/Gubb.Notifications.Generator.csproj"
                ? new[] { "netstandard2.0" }
                : path is "src/Gubb.Qt/Gubb.Qt.csproj" or "tools/Gubb.Qt.Compiler/Gubb.Qt.Compiler.csproj"
                    ? new[] { "net10.0" }
                : path is "samples/Calculator/Gubb.Calculator.csproj" or "samples/Calculator.Xaml/Gubb.Calculator.Xaml.csproj"
                    or "samples/Calculator.Qt/Gubb.Calculator.Qt.csproj"
                    or "samples/JobsDesk/Gubb.JobsDesk.csproj"
                    or "samples/JobsDesk.Qt/Gubb.JobsDesk.Qt.csproj"
                    or "samples/Junction/Gubb.Junction.csproj"
                    or "samples/XAMpLes/JobsDesk/Gubb.JobsDesk.Xaml.csproj"
                    or "samples/QuoteForm.CSharp/Gubb.QuoteForm.CSharp.csproj"
                    or "samples/ProjectWorkbench/Gubb.ProjectWorkbench.csproj"
                    or "tools/Gubb.Designer/Gubb.Designer.csproj"
                    or "tests/Gubb.Project.Tests/Gubb.Project.Tests.csproj"
                    ? new[] { "net10.0", "net10.0-windows" }
                    : path is "samples/Gubb.CustomControls/Gubb.CustomControls.csproj"
                        or "samples/Gubb.HelloWorld/Gubb.HelloWorld.csproj"
                        or "samples/ShippingBilling.Binding/ShippingBilling.Binding.csproj"
                        or "samples/XAMpLes/LiveDashboard/Gubb.LiveDashboard.Xaml.csproj"
                        or "samples/Contacts/Gubb.Contacts.csproj"
                        or "samples/QuoteForm.Direct/Gubb.QuoteForm.Direct.csproj"
                        or "samples/QuoteForm.Mvc/Gubb.QuoteForm.Mvc.csproj"
                        or "samples/QuoteForm.Mvvm/Gubb.QuoteForm.Mvvm.csproj"
                        or "samples/QuoteForm.Qt/Gubb.QuoteForm.Qt.csproj"
                        or "samples/ShippingBilling.Qt/Gubb.ShippingBilling.Qt.csproj"
                        or "samples/PictureChooser.Qt/Gubb.PictureChooser.Qt.csproj"
                        or "samples/SearchField.Library/Gubb.SearchField.csproj"
                        or "samples/SearchField.Consumer/Gubb.SearchField.Consumer.csproj"
                        ? new[] { "net10.0", "net10.0-windows" }
                    : path is "src/Gubb.Hosting.Desktop.Linux/Gubb.Hosting.Desktop.Linux.csproj"
                        or "samples/Gubb.Counter.Wayland/Gubb.Counter.Wayland.csproj"
                        or "tests/Gubb.Proofs.Wayland/Gubb.Proofs.Wayland.csproj"
                        ? new[] { "net10.0" }
                    : path is "src/Gubb.Hosting.Win32/Gubb.Hosting.Win32.csproj"
                    or "src/Gubb.Hosting.Desktop.Win32/Gubb.Hosting.Desktop.Win32.csproj"
                    or "tools/Gubb.WinFormsReference/Gubb.WinFormsReference.csproj"
                    or "src/Gubb.Platform.Win32/Gubb.Platform.Win32.csproj"
                    or "samples/Gubb.Playground.Win32/Gubb.Playground.Win32.csproj"
                    or "samples/Gubb.Counter.Win32/Gubb.Counter.Win32.csproj"
                    or "tests/Gubb.PlatformHarness/Gubb.PlatformHarness.csproj"
                    or "tests/Gubb.Proofs.Win32/Gubb.Proofs.Win32.csproj"
                    ? new[] { "net10.0-windows" }
                    : path is "samples/LiveDashboard/Gubb.LiveDashboard.csproj"
                        or "samples/Paint/Gubb.Paint.csproj"
                        ? new[] { "net10.0", "net10.0-windows" }
                    : [];
            Assert.That(localFrameworks, Is.EqualTo(expectedFrameworks), path);

            if (path is "samples/Calculator/Gubb.Calculator.csproj"
                or "tools/Gubb.Designer/Gubb.Designer.csproj")
            {
                var runtimeFrameworks = targetFrameworks
                    .Where(targetFramework => ((string?)targetFramework.Attribute("Condition"))?.Contains("RuntimeIdentifier", StringComparison.Ordinal) == true)
                    .Select(targetFramework => (Condition: (string?)targetFramework.Attribute("Condition"), Framework: targetFramework.Value))
                    .ToArray();
                Assert.That(runtimeFrameworks, Is.EquivalentTo(new[]
                {
                    ("'$(RuntimeIdentifier)' == 'win-x64'", "net10.0-windows"),
                    ("'$(RuntimeIdentifier)' == 'linux-x64'", "net10.0")
                }), path);
            }

            var platformProperty = path switch
            {
                "samples/Calculator.Xaml/Gubb.Calculator.Xaml.csproj" => "GubbCalculatorPlatform",
                "samples/JobsDesk/Gubb.JobsDesk.csproj" => "GubbJobsDeskPlatform",
                "samples/JobsDesk.Qt/Gubb.JobsDesk.Qt.csproj" => "GubbJobsDeskPlatform",
                "samples/Junction/Gubb.Junction.csproj" => "GubbJunctionPlatform",
                "samples/XAMpLes/JobsDesk/Gubb.JobsDesk.Xaml.csproj" => "GubbJobsDeskPlatform",
                "samples/ProjectWorkbench/Gubb.ProjectWorkbench.csproj" => "GubbPlatform",
                "samples/LiveDashboard/Gubb.LiveDashboard.csproj" => "GubbPlatform",
                "samples/XAMpLes/LiveDashboard/Gubb.LiveDashboard.Xaml.csproj" => "GubbPlatform",
                _ => null
            };

            if (platformProperty is not null)
            {
                var platformFrameworks = targetFrameworks
                    .Where(targetFramework => ((string?)targetFramework.Attribute("Condition"))?.Contains(platformProperty, StringComparison.Ordinal) == true)
                    .Select(targetFramework => (Condition: (string?)targetFramework.Attribute("Condition"), Framework: targetFramework.Value))
                    .ToArray();
                string linuxPlatform = platformProperty is "GubbCalculatorPlatform" or "GubbJobsDeskPlatform" or "GubbJunctionPlatform"
                    ? "Linux"
                    : "Wayland";
                Assert.That(platformFrameworks, Is.EquivalentTo(new[]
                {
                    ($"'$({platformProperty})' == 'Win32'", "net10.0-windows"),
                    ($"'$({platformProperty})' == '{linuxPlatform}'", "net10.0")
                }), path);

                if (platformProperty is "GubbCalculatorPlatform" or "GubbJobsDeskPlatform")
                {
                    var runtimePlatforms = project.Descendants(platformProperty)
                        .Where(element => ((string?)element.Attribute("Condition"))?.Contains("RuntimeIdentifier", StringComparison.Ordinal) == true)
                        .Select(element => (Condition: (string?)element.Attribute("Condition"), Platform: element.Value))
                        .ToArray();
                    Assert.That(runtimePlatforms, Is.EquivalentTo(new[]
                    {
                        ($"'$({platformProperty})' == '' and '$(RuntimeIdentifier)' == 'win-x64'", "Win32"),
                        ($"'$({platformProperty})' == '' and '$(RuntimeIdentifier)' == 'linux-x64'", "Linux")
                    }), path);
                }
            }
        }
    }

    [Test]
    public void ProductionProjectsDoNotReferenceToolsTestsOrTestPackages()
    {
        var root = RepositoryRoot;
        foreach (var path in ExpectedProjects.Where(path => path.StartsWith("src/", StringComparison.Ordinal)))
        {
            var project = XDocument.Load(Path.Combine(root, path));
            var references = project.Descendants("ProjectReference")
                .Select(reference => (string?)reference.Attribute("Include") ?? string.Empty);
            Assert.That(references.Any(reference => reference.Contains("tools", StringComparison.OrdinalIgnoreCase)
                || reference.Contains("tests", StringComparison.OrdinalIgnoreCase)), Is.False, path);

            var testPackages = project.Descendants("PackageReference")
                .Select(reference => (string?)reference.Attribute("Include") ?? string.Empty)
                .Where(package => package.Equals("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
                    || package.StartsWith("NUnit", StringComparison.OrdinalIgnoreCase)
                    || package.StartsWith("xunit", StringComparison.OrdinalIgnoreCase)
                    || package.StartsWith("MSTest", StringComparison.OrdinalIgnoreCase)
                    || package.StartsWith("Microsoft.TestPlatform", StringComparison.OrdinalIgnoreCase));
            Assert.That(testPackages, Is.Empty, path);
        }
    }

    private static string[] ReadReferences(string root, string projectPath)
    {
        var projectFile = Path.Combine(root, projectPath.Replace('/', Path.DirectorySeparatorChar));
        return XDocument.Load(projectFile).Descendants("ProjectReference")
            .Select(reference =>
            {
                var include = (string?)reference.Attribute("Include")
                    ?? throw new InvalidDataException($"Project reference in {projectPath} has no Include.");
                var normalizedInclude = include
                    .Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar);
                var absolutePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projectFile)!, normalizedInclude));
                return Path.GetRelativePath(root, absolutePath).Replace('\\', '/');
            })
            .ToArray();
    }
}
