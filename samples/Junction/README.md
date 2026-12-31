# Junction sample

[Program.cs](Program.cs) selects a form. In [JunctionForm.cs](JunctionForm.cs),
the default form loads [junction.html](junction.html) and registers the
component. `--junction-csharp` creates the same [JunctionControl](JunctionControl.cs)
from C#. Both forms use the stylesheet compiled from `junction.html`.

The plot has two independently prepared `Polyline` routes. The north route samples
a quadratic from `(0,0)` through `(50,100)` to `(100,0)` at 50 equal intervals,
then appends the tangent point `(125,-50)` to the same line. The second route
starts at `(100,0)` and continues to `(160,65)`. No chord joins the branches.

At the example's maximum camera zoom of 8 and a 150% display scale, the sampled
quadratic's stated chord-deviation bound is `200 / (4 × 50²) × 12 = 0.24` pixels.
The approximation stores 52 points in the prepared route and reuses that route
while painting. The caller chooses the interval count; this does not add a
retained curve primitive or automatic flattening to Gubb.

The plot begins paused so both train markers and their inspection regions are
stable. Resume requests the next frame while the trains move; Pause freezes the
phase and stops that control's frame requests. Press a train and release without
panning to select it. A captured drag pans, and a wheel zoom keeps the point under
the pointer in place. Selecting either train returns to following it. Marker
regions are named `train-north` and `train-south` and are declared only while
paused.

In `JunctionControl.BuildContentDrawing`, change the width argument in
`plot.DrawPolyline(NorthRoute.Line, 4, northColour)` from `4` to `8`.
Rebuild and run both forms. The north branch is wider and the south branch
keeps its original width. Both forms draw the same routes with this method.

Use the .NET 10 SDK and a working Vulkan driver. See the [source build prerequisites](https://tomp502.github.io/Gubb/build-and-distribute.html#source-heading) for Win32 build tools.
From the repository root on Windows, run either form.

```sh
dotnet run --project samples/Junction -c Debug -p:GubbJunctionPlatform=Win32 -- --junction
dotnet run --project samples/Junction -c Debug -p:GubbJunctionPlatform=Win32 -- --junction-csharp
```

In a Linux Wayland session, run either source form.

```sh
dotnet run --project samples/Junction -c LinuxDebug -p:GubbJunctionPlatform=Linux -- --junction
dotnet run --project samples/Junction -c LinuxDebug -p:GubbJunctionPlatform=Linux -- --junction-csharp
```

`--junction` selects the compiled HTML form. `--junction-csharp` creates the
equivalent tree directly in C#.

To use a local matched SDK which contains the drawing methods used here, set
`VERSION` to that exact SDK version and `FEED` to its package folder. The
Windows package route uses `Gubb.Windows`:

```sh
dotnet run --project samples/Junction -c PackageDebug -p:GubbJunctionPlatform=Win32 -p:GubbPackageVersion=VERSION -p:GUBB_PACKAGE_FEED=FEED -- --junction
dotnet run --project samples/Junction -c PackageDebug -p:GubbJunctionPlatform=Win32 -p:GubbPackageVersion=VERSION -p:GUBB_PACKAGE_FEED=FEED -- --junction-csharp
```

The Linux package route uses `Gubb.Linux`:

```sh
dotnet run --project samples/Junction -c LinuxPackageDebug -p:GubbJunctionPlatform=Linux -p:GubbPackageVersion=VERSION -p:GUBB_PACKAGE_FEED=FEED -- --junction
dotnet run --project samples/Junction -c LinuxPackageDebug -p:GubbJunctionPlatform=Linux -p:GubbPackageVersion=VERSION -p:GUBB_PACKAGE_FEED=FEED -- --junction-csharp
```

These commands describe source and package launch routes. They do not claim a
released SDK or a desktop visual check.
