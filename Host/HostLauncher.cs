using System.Diagnostics;
using System.IO;

namespace CopilotBuddy.Host
{
	/// <summary>Starts the headless host on demand (detached, no console window).</summary>
	internal static class HostLauncher
	{
		public static bool EnsureRunning(string pipeName, int timeoutMs = 45000)
		{
			var client = new ControlClient(pipeName);
			if (client.IsHostRunning())
				return true;

			string? exe = Environment.ProcessPath;
			if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
				return false;

			var startInfo = new ProcessStartInfo(exe)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
			};
			startInfo.ArgumentList.Add("serve");
			startInfo.ArgumentList.Add("--pipe=" + pipeName);
			startInfo.ArgumentList.Add("--detach");

			Process? process;
			try
			{
				process = Process.Start(startInfo);
			}
			catch
			{
				return false;
			}

			var stopwatch = Stopwatch.StartNew();
			while (stopwatch.ElapsedMilliseconds < timeoutMs)
			{
				if (client.IsHostRunning(300))
					return true;

				if (process != null)
				{
					try
					{
						if (process.HasExited)
							return false;
					}
					catch { /* access denied — keep waiting */ }
				}

				Thread.Sleep(300);
			}

			return false;
		}
	}
}
