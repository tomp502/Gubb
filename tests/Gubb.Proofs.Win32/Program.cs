try
{
    if (args is ["--help"] or ["-h"])
    {
        Console.WriteLine("Gubb.Proofs.Win32 --check-binding-lifetimes | --check-publication | --check-native-cleanup-lifetimes | --geometry-form | --frame-proof [--renderer vulkan|gdi] | --gdi-text-proof | --vulkan-child");
        return 0;
    }
    if (args is ["--check-binding-lifetimes"])
        return Gubb.Proofs.Win32.BindingLifetimeCheck.CheckLifetimes();
    if (args is ["--check-publication"])
        return Gubb.Proofs.Win32.PublicationCheck.CheckPublication();
    if (args is ["--check-native-cleanup-lifetimes"])
        return Gubb.Proofs.Win32.NativeCleanupLifetimeCheck.Run();
    if (args is ["--vulkan-child"])
        return Gubb.Proofs.Win32.Win32ChildVulkanProof.Run(string.Equals(Environment.GetEnvironmentVariable("GUBB_WINDOW_DIAGNOSTICS"), "1", StringComparison.Ordinal));
    if (args is ["--geometry-form"])
        return Gubb.Proofs.Win32.LeafProofs.RunGeometry();
    if (args is ["--gdi-text-proof"])
        return Gubb.Proofs.Win32.GdiTextProof.Run();
    if (args is ["--frame-proof"] or ["--frame-proof", "--renderer", "vulkan"])
        return Gubb.Proofs.Win32.LeafProofs.RunFrameProof(gdi: false);
    if (args is ["--frame-proof", "--renderer", "gdi"])
        return Gubb.Proofs.Win32.LeafProofs.RunFrameProof(gdi: true);
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    return 1;
}

Console.Error.WriteLine("Use Gubb.Proofs.Win32 --check-binding-lifetimes, --check-publication, --check-native-cleanup-lifetimes, --geometry-form, --frame-proof [--renderer vulkan|gdi], --gdi-text-proof, or --vulkan-child.");
return 2;
