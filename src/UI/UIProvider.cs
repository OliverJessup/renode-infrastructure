//
// Copyright (c) 2010-2026 Antmicro
//
// This file is licensed under the MIT License.
// Full license text is available in 'licenses/MIT.txt'.
//

using System;
using System.Diagnostics;

using Antmicro.Renode.Core;
using Antmicro.Renode.Logging;
using Antmicro.Renode.Utilities;

namespace Antmicro.Renode.UI
{
    class UIProvider : IDisposable
    {
        public UIProvider(int port)
        {
            uiPort = port;
            var binaryPath = UIExecutableName;

            if(RuntimeInfo.IsWindows())
            {
                binaryPath += ".exe";
            }
            if(!PlatformFileLoader.TryFindPlatformFile(binaryPath, out uiPath))
            {
                Logger.Log(LogLevel.Error, "Couldn't find the {0} executable", UIExecutableName);
                return;
            }
            if(RuntimeInfo.IsMacOS())
            {
                SignRenodeUI(uiPath);
            }
            process = new Process
            {
                StartInfo = StartInfo,
                EnableRaisingEvents = true
            };
            process.Exited += ProcessExited;
            process.Start();
            uptime.Start();
        }

        public void Dispose()
        {
            if(process == null)
            {
                return;
            }
            // We are shutting down: the UI being killed here is expected, not a
            // launch failure, so stop listening before it exits.
            disposing = true;
            process.Exited -= ProcessExited;
            try
            {
                if(!process.HasExited)
                {
                    process.Kill();
                    process.WaitForExit(UIExitTimeoutMs);
                }
            }
            catch(InvalidOperationException)
            {
                // Already gone.
            }
            process.Dispose();
            process = null;
        }

        public event Action WindowClosed;

        private static void SignRenodeUI(string path)
        {
            using(var proc = new Process
            {
                StartInfo = new ProcessStartInfo { FileName = "codesign", ArgumentList = { "--sign", "-", "--force", path } },
                EnableRaisingEvents = true
            })
            {
                proc.Start();
                proc.WaitForExit();
            }
        }

        private static void ShowXwtError(string primary, string secondary)
        {
            // Try to quickly spin up Xwt to show the message
            var provider = XwtProvider.Create(null);
            if(provider == null)
            {
                // Failed to open Xwt, at least print to console
                Logger.Log(LogLevel.Error, "{0}\n{1}", primary, secondary);
                return;
            }
            using(provider)
            {
                if(RuntimeInfo.IsMacOS())
                {
                    CrashHandler.ShowErrorWindow($"{primary}\n{secondary}");
                }
                else
                {
                    Xwt.MessageDialog.ShowError(primary, secondary);
                }
            }
        }

        private void ProcessExited(object _, EventArgs __)
        {
            if(disposing)
            {
                return;
            }
            // webkit2gtk (which is what renode-ui uses on Linux) silently crashes on some Nvidia GPUs, so try forcing software rendering if we crashed
            if(RuntimeInfo.IsLinux() && process.ExitCode != 0 && !triedSettingSoftwareGL)
            {
                Logger.Log(LogLevel.Info, "Failed to launch renode-ui, trying again with software-only libgl");
                triedSettingSoftwareGL = true;
                var startInfo = StartInfo;
                startInfo.Environment["LIBGL_ALWAYS_SOFTWARE"] = "true";
                process = new Process
                {
                    StartInfo = startInfo,
                    EnableRaisingEvents = true
                };
                process.Exited += ProcessExited;
                process.Start();
                uptime.Restart();
                return;
            }
            // A non-zero exit only means a failed launch if the UI died during
            // startup. Once it has been up, closing the window (or Renode
            // quitting under it) also exits non-zero, which is a normal close.
            if(process.ExitCode != 0 && uptime.ElapsedMilliseconds < LaunchFailureWindowMs)
            {
                // No browser advice for macOS since it should have Safari pre-installed
                var advice = "";
                if(RuntimeInfo.IsWindows())
                {
                    advice = "Make sure you have WebView2 installed";
                }
                else if(RuntimeInfo.IsLinux())
                {
                    advice = "Make sure you have libwebkit2gtk 4.0 or 4.1 installed";
                }
                else
                {
                    advice = $"This is possible if auto-signing failed. Try running the following command in a terminal:\ncodesign --sign - --force '{uiPath}'";
                }
                ShowXwtError("Failed to launch renode-ui", advice);
            }
            // Not on this thread: WindowClosed is Emulator.Exit, and when the UI
            // closes itself because Renode is quitting, Exit is already running
            // and holds its lock while it disposes this provider, which waits
            // for this Exited handler to finish. Calling it here deadlocks that
            // (Renode never exits after `quit`).
            var windowClosed = WindowClosed;
            if(windowClosed != null)
            {
                System.Threading.ThreadPool.QueueUserWorkItem(_ => windowClosed());
            }
        }

        private ProcessStartInfo StartInfo => new ProcessStartInfo { FileName = uiPath, ArgumentList = { "--renode-port=" + uiPort.ToString() } };

        private Process process;

        private bool triedSettingSoftwareGL = false;
        private volatile bool disposing;

        private readonly Stopwatch uptime = new Stopwatch();

        private readonly string uiPath;
        private readonly int uiPort;

        private const string UIExecutableName = "renode-ui";
        private const int LaunchFailureWindowMs = 5000;
        private const int UIExitTimeoutMs = 2000;
    }
}
