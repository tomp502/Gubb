using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Gubb.Designer.CanvasProtocol;

namespace Gubb.VisualStudio;

internal sealed class CanvasWorkerClient : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private Process? _process;
    private bool _disposed;

    public Task<CanvasResponse> SendAsync(CanvasRequest request)
    {
        return Task.Run(async () =>
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                Process process = GetOrStartProcess();
                Stream input = process.StandardInput.BaseStream;
                Stream output = process.StandardOutput.BaseStream;
                CanvasWire.Write(input, request);
                CanvasResponse? response = CanvasWire.Read<CanvasResponse>(output);
                if (response is null)
                {
                    throw new EndOfStreamException("The Gubb canvas worker closed its output pipe.");
                }
                return response;
            }
            catch
            {
                StopProcess();
                throw;
            }
            finally
            {
                _gate.Release();
            }
        });
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
        }
        StopProcess();
    }

    private Process GetOrStartProcess()
    {
        lock (_sync)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(CanvasWorkerClient));
            if (_process is { HasExited: false })
                return _process;
            _process?.Dispose();
            _process = null;

            string worker = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!, "CanvasWorker", "Gubb.Designer.exe");
            if (!File.Exists(worker))
                throw new FileNotFoundException("The Gubb canvas worker is missing from the VSIX CanvasWorker folder. Rebuild or reinstall the extension.", worker);
            var start = new ProcessStartInfo(worker, "--visual-studio-canvas")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(worker)!
            };
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            if (!process.Start())
                throw new InvalidOperationException("The Gubb canvas worker could not be started.");
            _ = process.StandardError.ReadToEndAsync();
            _process = process;
            return process;
        }
    }

    private void StopProcess()
    {
        Process? process;
        lock (_sync)
        {
            process = _process;
            _process = null;
        }
        if (process is null)
            return;
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        process.Dispose();
    }
}
