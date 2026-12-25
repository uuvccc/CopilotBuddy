using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using GreenMagic;
using Styx;
using Styx.Helpers;
using Styx.Localization;
using Styx.Logic.BehaviorTree;
using Styx.Logic.Combat;
using Styx.Plugins;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace CopilotBuddy.Host
{
	/// <summary>
	/// The long-running headless host: attaches to WoW, initializes the bot core
	/// (routines, bot bases, optional plugins), then serves the control channel
	/// (named pipe + optional HTTP) until a shutdown command or Ctrl+C arrives.
	/// </summary>
	internal static class HeadlessHost
	{
		public static int Run(HostOptions options)
		{
			ConfigureLogging();

			try { Globalization.ApplyLanguage(StyxSettings.Instance?.Language); }
			catch { /* language file missing — keep defaults */ }

			Console.WriteLine("CopilotBuddy {0} (headless host)", Program.Version);
			Console.WriteLine("Base directory: {0}", AppDomain.CurrentDomain.BaseDirectory);

			using var shutdown = new ManualResetEventSlim(false);
			Memory? memory = null;
			Mutex? mutex = null;
			ControlServer? controlServer = null;
			HttpApiServer? httpServer = null;
			int attachedPid = 0;

			try
			{
				if (!options.NoAttach)
				{
					if (!TryAttach(options, out memory, out mutex, out attachedPid))
						return 3;

					InitializeCore(options);
				}
				else
				{
					Logging.Write("--no-attach: control channel only (no WoW attachment)");
				}

				var controller = new BotController(() => shutdown.Set());

				controlServer = new ControlServer(options.PipeName, controller);
				controlServer.Start();
				Console.WriteLine("Control pipe:   {0}", options.PipeFullName);

				if (options.HttpEndpoint != null)
				{
					try
					{
						httpServer = HttpApiServer.Start(options.HttpEndpoint, controller);
						Console.WriteLine("HTTP API:       {0}", httpServer.Url);
					}
					catch (Exception ex)
					{
						Console.Error.WriteLine("HTTP API disabled: " + ex.Message);
					}
				}
				else
				{
					Console.WriteLine("HTTP API:       disabled (--http=off)");
				}

				ApplyStartupOptions(options, controller);

				Console.CancelKeyPress += (_, e) =>
				{
					e.Cancel = true;
					shutdown.Set();
				};

				Console.WriteLine("Host ready. Press Ctrl+C or send 'shutdown' to stop.");
				shutdown.Wait();
				Logging.Write("Shutdown requested — stopping host.");
				return 0;
			}
			finally
			{
				httpServer?.Dispose();
				controlServer?.Dispose();
				Cleanup(memory, mutex, attachedPid);
			}
		}

		#region Attach

		private static bool TryAttach(HostOptions options, out Memory? memory, out Mutex? mutex, out int pid)
		{
			memory = null;
			mutex = null;
			pid = 0;

			Logging.Write("Searching for WoW process...");

			var candidates = new List<Process>();
			if (options.Pid > 0)
			{
				try
				{
					Process proc = Process.GetProcessById(options.Pid);
					if (!proc.HasExited)
						candidates.Add(proc);
				}
				catch
				{
					Logging.Write("Process with PID {0} not found or inaccessible.", options.Pid);
				}
			}
			else
			{
				foreach (string name in new[] { "Wow", "WoW", "Luacct" })
					candidates.AddRange(Process.GetProcessesByName(name));
			}

			foreach (Process proc in candidates)
			{
				try
				{
					if (proc.HasExited)
						continue;

					int build = proc.MainModule?.FileVersionInfo.FilePrivatePart ?? 0;
					if (build != ObjectManager.SupportedBuild && build != 0)
					{
						Logging.WriteDebug("Skipping PID {0}: build {1} is not {2}", proc.Id, build, ObjectManager.SupportedBuild);
						continue;
					}

					using (var probe = new Memory(proc.Id))
					{
						if (probe.Read<byte>(Styx.Offsets.GlobalOffsets.InGame) == 0)
						{
							Logging.WriteDebug("Skipping PID {0}: not logged in", proc.Id);
							continue;
						}
					}

					Mutex claim = ProcessMutex.Create(proc.Id, out bool createdNew);
					if (!createdNew)
					{
						claim.Close();
						Logging.WriteDebug("Skipping PID {0}: already claimed by another CopilotBuddy", proc.Id);
						continue;
					}

					var wowMemory = new Memory(proc.Id);
					if (wowMemory.Read<byte>(Styx.Offsets.GlobalOffsets.InGame) == 0)
					{
						wowMemory.Dispose();
						claim.Close();
						continue;
					}

					ObjectManager.Initialize(wowMemory);

					memory = wowMemory;
					mutex = claim;
					pid = proc.Id;
					Logging.Write("Attached to WoW with ID {0}", proc.Id);
					return true;
				}
				catch (Exception ex)
				{
					Logging.WriteDebug("Attach attempt for PID {0} failed: {1}", proc.Id, ex.Message);
				}
			}

			Logging.Write("No available WoW process found. Launch WoW 3.3.5a (build 12340) and log in first.");
			return false;
		}

		#endregion

		#region Core initialization (mirrors MainWindow startup order)

		private static void InitializeCore(HostOptions options)
		{
			TreeRoot.Initialize();

			LocalPlayer? me = ObjectManager.Me;
			if (me != null)
			{
				Logging.Write("Character is a level {0} {1} {2}", me.Level, me.Race, me.Class);
				Logging.Write("Current zone is {0}", me.RealZoneText);
			}

			try
			{
				CharacterSettings.Initialize();
				StyxSettings.Instance?.Load();
				LevelbotSettings.Instance?.Load();
			}
			catch (Exception ex)
			{
				Logging.WriteException(ex);
			}

			try
			{
				RoutineManager.Init();
				Logging.Write("Combat routine loaded: {0}", RoutineManager.Current != null);
			}
			catch (Exception ex)
			{
				Logging.WriteException(ex);
			}

			try
			{
				string botsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Bots");
				if (Directory.Exists(botsPath))
					BotManager.Instance.LoadBots(botsPath);
			}
			catch (Exception ex)
			{
				Logging.WriteException(ex);
			}

			if (options.Plugins.Length > 0)
			{
				try
				{
					// Plugins compiled at runtime may reference System.Drawing.Common.
					try { _ = System.Drawing.Font.FromHdc(IntPtr.Zero); } catch { }

					string[] enabled = options.Plugins.Length == 1
						&& options.Plugins[0].Equals("all", StringComparison.OrdinalIgnoreCase)
							? CharacterSettings.Instance?.EnabledPlugins ?? Array.Empty<string>()
							: options.Plugins;

					PluginManager.Initialize(enabled);
				}
				catch (Exception ex)
				{
					Logging.WriteException(ex);
				}
			}
			else
			{
				Logging.Write("Plugins disabled (use --plugins=all or --plugins=Name1,Name2 to enable).");
			}
		}

		private static void ApplyStartupOptions(HostOptions options, BotController controller)
		{
			if (!string.IsNullOrWhiteSpace(options.BotName))
			{
				ControlResponse response = controller.Execute(new ControlRequest
				{
					Cmd = "select-bot",
					Args = new JsonObject { ["name"] = options.BotName },
				});
				LogStartupResult("select-bot", response);
			}

			if (!string.IsNullOrWhiteSpace(options.ProfilePath))
			{
				ControlResponse response = controller.Execute(new ControlRequest
				{
					Cmd = "load-profile",
					Args = new JsonObject { ["path"] = options.ProfilePath },
				});
				LogStartupResult("load-profile", response);
			}

			if (options.AutoStart)
			{
				ControlResponse response = controller.Execute(new ControlRequest { Cmd = "start" });
				LogStartupResult("start", response);
			}
		}

		private static void LogStartupResult(string step, ControlResponse response)
		{
			if (response.Ok)
				Logging.Write("Startup {0}: ok", step);
			else
				Logging.Write("Startup {0} failed: {1}", step, response.Error);
		}

		#endregion

		#region Logging / cleanup

		private static void ConfigureLogging()
		{
			try
			{
				string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
				Directory.CreateDirectory(logDir);
				DateTime now = DateTime.Now;
				Logging.LogFilePath = Path.Combine(logDir, $"{now:yyyy-MM-dd_HHmm}_{Environment.ProcessId}_host.log");
			}
			catch
			{
				// file logging is best-effort
			}

			LogBuffer.Install(Console.Out);
		}

		private static void Cleanup(Memory? memory, Mutex? mutex, int pid)
		{
			try
			{
				if (TreeRoot.State != TreeRootState.Stopped)
				{
					TreeRoot.Stop("host shutdown");
					TreeRoot.WaitForStop(5000);
				}
			}
			catch { /* bot thread already gone */ }

			try
			{
				if (PluginManager.IsInitialized)
				{
					PluginManager.IsTearingDown = true;
					foreach (PluginContainer container in PluginManager.Plugins)
					{
						try { container.Enabled = false; } catch { }
					}
				}
			}
			catch { /* nothing to release */ }

			try { mutex?.Dispose(); } catch { }
			try { memory?.Dispose(); } catch { }

			if (pid != 0)
				Logging.Write("Detached from WoW (PID {0}).", pid);
		}

		#endregion
	}
}
