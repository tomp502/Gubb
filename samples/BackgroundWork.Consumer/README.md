# Background work consumer

This package-only sample calculates a bounded local sum on a worker and posts
the result back to its owning Gubb window. Start replaces and cancels the prior
request; Cancel and window close retire the current request before cancellation.
Cancel updates the status immediately, and the worker does not post a result for
that cancellation.
The deliberate-failure checkbox exercises error reporting without changing the
last successful result. No network, account or file access is used.

The bounded sum runs in ten chunks with a cancellable 100 ms pause between
chunks, giving Start, replacement and Cancel a visible window of about one
second without spinning or doing artificial CPU work.

The worker receives copied input, a cancellation token and the window's captured
`UiPostHandle`. It does not read controls or window properties. A success or
error is posted through that window's queue; its callback checks the exact
current request before changing UI state. If an older success was already
queued when a replacement starts, the callback leaves the replacement alone.
Cancellation has no result callback because the UI already reports it when the
request is retired. The worker signals completion from `finally`; a
lock disposes its cancellation source after any in-flight
cancellation call ends, whether posting succeeds or is refused. Closing never
waits for the worker.

## Visual Studio

This package-only project defaults to the matched `0.8.1` kit on
Windows. The same version is used by the Win32 and Wayland package references
and the form compiler. Register the feed containing that kit once in Visual
Studio under **Tools → Options → NuGet Package Manager → Package Sources**.
Then open `Gubb.BackgroundWork.Consumer.csproj`, restore and press F5 with the
`Project` profile. Select the `WaylandDebug` configuration and run the
Wayland target in a local Wayland session.

The default Win32 target is `net10.0-windows`; `WaylandDebug` selects the
Wayland target, Linux RID and portable debug symbols. The project keeps
`GubbPackageVersion` and `GUBB_PACKAGE_FEED` overridable for another matched
kit. See the public [first application guide](https://tomp502.github.io/Gubb/first-application.html)
for SDK and project setup.

## Build outside the checkout

Copy this directory to a separate working folder. Use the exact matched version
and package feed supplied with the SDK release being evaluated; the sample
does not select or publish an SDK itself. Keep `Gubb.Windows` or `Gubb.Wayland`
and `Gubb.Build` on that same version. The local feed must also contain the
matched runtime packages.

Windows PowerShell:

```powershell
$env:GUBB_PACKAGE_FEED = Read-Host 'Absolute path to the matched package feed'
$packageVersion = Read-Host 'Matched kit GubbPackageVersion'
dotnet restore .\Gubb.BackgroundWork.Consumer.csproj -p:GubbBackgroundPlatform=Win32 -p:GubbPackageVersion=$packageVersion
dotnet build .\Gubb.BackgroundWork.Consumer.csproj -c Release -p:GubbBackgroundPlatform=Win32 -p:GubbPackageVersion=$packageVersion --no-restore
dotnet publish .\Gubb.BackgroundWork.Consumer.csproj -c Release -p:GubbBackgroundPlatform=Win32 -p:GubbPackageVersion=$packageVersion --no-restore -o .\publish\win32
```

Linux with Wayland:

```sh
read -r -p 'Absolute path to the matched package feed: ' GUBB_PACKAGE_FEED
read -r -p 'Matched kit GubbPackageVersion: ' package_version
export GUBB_PACKAGE_FEED
dotnet restore Gubb.BackgroundWork.Consumer.csproj -p:GubbBackgroundPlatform=Wayland -p:GubbPackageVersion="$package_version"
dotnet build Gubb.BackgroundWork.Consumer.csproj -c Release -p:GubbBackgroundPlatform=Wayland -p:GubbPackageVersion="$package_version" --no-restore
dotnet publish Gubb.BackgroundWork.Consumer.csproj -c Release -p:GubbBackgroundPlatform=Wayland -p:GubbPackageVersion="$package_version" --no-restore -o ./publish/wayland
```

Both routes compile `BackgroundWork.html` and `BackgroundWork.css` through the
ordinary `GubbForm` build integration. Keep the platform runtime and compiler
package on the same version when building against a released SDK.
