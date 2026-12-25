using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Styx;
using Styx.Helpers;
using Styx.Logic.BehaviorTree;
using Styx.Logic.Combat;
using Styx.Logic.Pathing;
using Styx.Logic.Profiles;
using Styx.Plugins;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace CopilotBuddy.Host
{
	/// <summary>
	/// Executes control commands against the bot core (attach state, TreeRoot, navigation, Lua).
	/// Runs inside the host process. All commands are serialized so core state is not mutated
	/// from two callers at once.
	/// </summary>
	internal sealed class BotController
	{
		private readonly object _gate = new object();
		private readonly Action _requestShutdown;
		private readonly DateTime _startedAt = DateTime.Now;

		public BotController(Action requestShutdown)
		{
			_requestShutdown = requestShutdown;
		}

		/// <summary>Parses one JSON line and returns one JSON line.</summary>
		public string ExecuteRaw(string line)
		{
			ControlRequest? request;
			try
			{
				request = JsonSerializer.Deserialize<ControlRequest>(line, Protocol.JsonOptions);
			}
			catch (JsonException ex)
			{
				return ControlResponse.Failure(0, "invalid json: " + ex.Message).ToJson();
			}

			if (request == null)
				return ControlResponse.Failure(0, "invalid json").ToJson();

			return Execute(request).ToJson();
		}

		public ControlResponse Execute(ControlRequest request)
		{
			lock (_gate)
			{
				try
				{
					switch ((request.Cmd ?? string.Empty).Trim().ToLowerInvariant())
					{
						case "ping":
							return ControlResponse.Success(request.Id, new JsonObject
							{
								["pong"] = true,
								["uptimeSeconds"] = (long)(DateTime.Now - _startedAt).TotalSeconds,
							});

						case "status":
							return ControlResponse.Success(request.Id, BuildStatus());

						case "bots":
							return ControlResponse.Success(request.Id, BuildBots());

						case "select-bot":
							return SelectBot(request);

						case "load-profile":
							return LoadProfile(request);

						case "start":
							return StartBot(request);

						case "stop":
							return StopBot(request);

						case "pause":
							TreeRoot.Pause();
							return ControlResponse.Success(request.Id, BuildBotState());

						case "resume":
							TreeRoot.Resume();
							return ControlResponse.Success(request.Id, BuildBotState());

						case "move":
							return Move(request);

						case "stopmove":
							WoWMovement.MoveStop();
							return ControlResponse.Success(request.Id, new JsonObject { ["stopped"] = true });

						case "lua":
							return RunLua(request);

						case "logs":
							return ControlResponse.Success(request.Id, new JsonObject
							{
								["entries"] = LogBuffer.Snapshot(ArgReader.GetInt(request.Args, "count", 50)),
							});

						case "shutdown":
							_requestShutdown();
							return ControlResponse.Success(request.Id, new JsonObject { ["shuttingDown"] = true });

						default:
							return ControlResponse.Failure(request.Id, $"unknown command '{request.Cmd}'");
					}
				}
				catch (Exception ex)
				{
					return ControlResponse.Failure(request.Id, ex.Message);
				}
			}
		}

		#region Status / inventory

		private JsonObject BuildStatus()
		{
			bool attached = ObjectManager.Wow != null;
			LocalPlayer? me = ObjectManager.Me;

			var status = new JsonObject
			{
				["attached"] = attached,
				["wowPid"] = ObjectManager.WoWProcess?.Id ?? 0,
				["inGame"] = StyxWoW.IsInGame,
				["navLoaded"] = Navigator.IsNavigatorLoaded,
				["uptimeSeconds"] = (long)(DateTime.Now - _startedAt).TotalSeconds,
			};

			if (me != null)
			{
				status["character"] = new JsonObject
				{
					["name"] = me.Name ?? string.Empty,
					["level"] = me.Level,
					["class"] = me.Class.ToString(),
					["race"] = me.Race.ToString(),
					["zone"] = me.RealZoneText ?? string.Empty,
					["mapId"] = me.MapId,
					["alive"] = me.IsAlive,
					["health"] = me.CurrentHealth,
					["maxHealth"] = me.MaxHealth,
					["location"] = new JsonObject
					{
						["x"] = me.Location.X,
						["y"] = me.Location.Y,
						["z"] = me.Location.Z,
					},
				};
			}

			status["bot"] = BuildBotState();
			status["stats"] = new JsonObject
			{
				["mobsKilled"] = InfoPanel.MobsKilled,
				["loots"] = InfoPanel.Loots,
				["deaths"] = InfoPanel.Deaths,
				["xpPerHour"] = InfoPanel.XPPerHour,
				["sessionSeconds"] = (long)InfoPanel.SessionTime.TotalSeconds,
			};
			status["plugins"] = new JsonObject
			{
				["loaded"] = SafePluginCount(),
			};

			return status;
		}

		private static JsonObject BuildBotState()
		{
			return new JsonObject
			{
				["current"] = BotManager.Current?.Name ?? string.Empty,
				["state"] = TreeRoot.State.ToString(),
				["running"] = TreeRoot.IsRunning,
				["paused"] = TreeRoot.IsPaused,
				["status"] = TreeRoot.StatusText ?? string.Empty,
				["goal"] = TreeRoot.GoalText ?? string.Empty,
				["ticksPerSecond"] = TreeRoot.TicksPerSecond,
			};
		}

		private static JsonObject BuildBots()
		{
			var bots = new JsonArray();
			foreach (KeyValuePair<string, BotBase> entry in BotManager.Instance.Bots)
			{
				bots.Add(new JsonObject
				{
					["name"] = entry.Key,
					["displayName"] = entry.Value?.Name ?? entry.Key,
					["requiresProfile"] = entry.Value?.RequiresProfile ?? false,
					["isCurrent"] = ReferenceEquals(entry.Value, BotManager.Current),
				});
			}

			return new JsonObject
			{
				["current"] = BotManager.Current?.Name ?? string.Empty,
				["bots"] = bots,
			};
		}

		private static int SafePluginCount()
		{
			try { return PluginManager.Plugins?.Count ?? 0; }
			catch { return 0; }
		}

		#endregion

		#region Bot lifecycle

		private ControlResponse SelectBot(ControlRequest request)
		{
			string? name = ArgReader.GetString(request.Args, "name") ?? ArgReader.GetString(request.Args, "bot");
			if (string.IsNullOrWhiteSpace(name))
				return ControlResponse.Failure(request.Id, "'select-bot' requires 'name'");

			BotBase? bot = FindBot(name!);
			if (bot == null)
			{
				return ControlResponse.Failure(request.Id,
					$"bot '{name}' not found. Available: {string.Join(", ", BotManager.Instance.Bots.Keys)}");
			}

			BotManager.Instance.SetCurrent(bot);
			return ControlResponse.Success(request.Id, BuildBotState());
		}

		private ControlResponse LoadProfile(ControlRequest request)
		{
			string? path = ArgReader.GetString(request.Args, "path") ?? ArgReader.GetString(request.Args, "profile");
			if (string.IsNullOrWhiteSpace(path))
				return ControlResponse.Failure(request.Id, "'load-profile' requires 'path'");

			string full = Path.GetFullPath(path!);
			if (!File.Exists(full))
				return ControlResponse.Failure(request.Id, "profile not found: " + full);

			ProfileManager.LoadNew(full);
			return ControlResponse.Success(request.Id, new JsonObject
			{
				["loaded"] = full,
				["profile"] = Path.GetFileName(full),
			});
		}

		private ControlResponse StartBot(ControlRequest request)
		{
			string? botName = ArgReader.GetString(request.Args, "bot");
			string? profile = ArgReader.GetString(request.Args, "profile");

			if (!string.IsNullOrWhiteSpace(profile))
			{
				string full = Path.GetFullPath(profile!);
				if (!File.Exists(full))
					return ControlResponse.Failure(request.Id, "profile not found: " + full);
				ProfileManager.LoadNew(full);
			}

			if (!string.IsNullOrWhiteSpace(botName))
			{
				BotBase? bot = FindBot(botName!);
				if (bot == null)
				{
					return ControlResponse.Failure(request.Id,
						$"bot '{botName}' not found. Available: {string.Join(", ", BotManager.Instance.Bots.Keys)}");
				}
				BotManager.Instance.SetCurrent(bot);
			}

			if (BotManager.Current == null)
				return ControlResponse.Failure(request.Id, "no bot selected; call 'select-bot' first");

			if (TreeRoot.State != TreeRootState.Stopped)
			{
				try { TreeRoot.WaitForStop(10000); }
				catch { /* called from the bot thread — ignore */ }
			}

			TreeRoot.Start();

			JsonObject state = BuildBotState();
			if (TreeRoot.State == TreeRootState.Stopped)
			{
				string detail = string.IsNullOrWhiteSpace(TreeRoot.StatusText)
					? "not in game, no profile, or a combat routine failed to load"
					: TreeRoot.StatusText;
				return ControlResponse.Failure(request.Id, "bot did not start: " + detail);
			}

			state["started"] = true;
			return ControlResponse.Success(request.Id, state);
		}

		private ControlResponse StopBot(ControlRequest request)
		{
			if (TreeRoot.State == TreeRootState.Stopped)
				return ControlResponse.Success(request.Id, BuildBotState());

			TreeRoot.Stop("api request");

			bool stopped = false;
			try { stopped = TreeRoot.WaitForStop(ArgReader.GetInt(request.Args, "timeoutMs", 10000)); }
			catch { /* called from the bot thread — stop is still pending */ }

			JsonObject state = BuildBotState();
			state["stopped"] = stopped;
			return ControlResponse.Success(request.Id, state);
		}

		private static BotBase? FindBot(string name)
		{
			Dictionary<string, BotBase> bots = BotManager.Instance.Bots;

			if (bots.TryGetValue(name, out BotBase? exact) && exact != null)
				return exact;

			foreach (KeyValuePair<string, BotBase> entry in bots)
			{
				if (entry.Key.Contains(name, StringComparison.OrdinalIgnoreCase))
					return entry.Value;
			}

			return null;
		}

		#endregion

		#region Movement / scripting

		private ControlResponse Move(ControlRequest request)
		{
			if (ObjectManager.Me == null)
				return ControlResponse.Failure(request.Id, "not attached to WoW");

			double? x = ArgReader.GetDouble(request.Args, "x");
			double? y = ArgReader.GetDouble(request.Args, "y");
			double? z = ArgReader.GetDouble(request.Args, "z");

			if (x == null || y == null || z == null)
				return ControlResponse.Failure(request.Id, "'move' requires numeric x, y and z");

			WoWMovement.ClickToMove(new WoWPoint((float)x.Value, (float)y.Value, (float)z.Value));

			return ControlResponse.Success(request.Id, new JsonObject
			{
				["moving"] = true,
				["destination"] = new JsonObject
				{
					["x"] = x.Value,
					["y"] = y.Value,
					["z"] = z.Value,
				},
			});
		}

		private ControlResponse RunLua(ControlRequest request)
		{
			if (ObjectManager.Wow == null)
				return ControlResponse.Failure(request.Id, "not attached to WoW");

			string? script = ArgReader.GetString(request.Args, "script") ?? ArgReader.GetString(request.Args, "code");
			if (string.IsNullOrWhiteSpace(script))
				return ControlResponse.Failure(request.Id, "'lua' requires 'script'");

			List<string>? values = Lua.GetReturnValues(script!);

			var returns = new JsonArray();
			if (values != null)
			{
				foreach (string value in values)
					returns.Add(value);
			}

			return ControlResponse.Success(request.Id, new JsonObject { ["returns"] = returns });
		}

		#endregion
	}
}
