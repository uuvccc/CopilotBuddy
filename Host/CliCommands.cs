using System.Text.Json.Nodes;

namespace CopilotBuddy.Host
{
	/// <summary>
	/// CLI subcommands. Each one is a thin client that forwards a control request to the
	/// running host over the named pipe (starting the host when needed).
	/// </summary>
	internal static class CliCommands
	{
		public static int Run(string command, string[] args)
		{
			HostOptions options = HostOptions.Parse(args);
			var client = new ControlClient(options.PipeName);

			try
			{
				switch (command)
				{
					case "ping":
						return Forward(options, client, "ping", null, false);

					case "status":
						return Forward(options, client, "status", null, false);

					case "bots":
						return Forward(options, client, "bots", null, false);

					case "logs":
						return Forward(options, client, "logs", new JsonObject { ["count"] = options.LogCount }, false);

					case "start":
					{
						var payload = new JsonObject();
						string? bot = options.BotName ?? FirstPositional(options);
						if (!string.IsNullOrWhiteSpace(bot)) payload["bot"] = bot;
						if (!string.IsNullOrWhiteSpace(options.ProfilePath)) payload["profile"] = options.ProfilePath;
						return Forward(options, client, "start", payload, true);
					}

					case "stop":
						return Forward(options, client, "stop", null, true);

					case "pause":
						return Forward(options, client, "pause", null, true);

					case "resume":
						return Forward(options, client, "resume", null, true);

					case "select-bot":
					case "selectbot":
					{
						string? name = FirstPositional(options) ?? options.BotName;
						if (string.IsNullOrWhiteSpace(name))
						{
							Console.Error.WriteLine("error: select-bot requires a bot name, e.g. 'select-bot Questing'");
							return 2;
						}
						return Forward(options, client, "select-bot", new JsonObject { ["name"] = name }, true);
					}

					case "load-profile":
					case "loadprofile":
					{
						string? path = FirstPositional(options) ?? options.ProfilePath;
						if (string.IsNullOrWhiteSpace(path))
						{
							Console.Error.WriteLine("error: load-profile requires a file path");
							return 2;
						}
						return Forward(options, client, "load-profile", new JsonObject { ["path"] = path }, true);
					}

					case "move":
						return Move(options, client);

					case "stopmove":
						return Forward(options, client, "stopmove", null, true);

					case "lua":
					{
						string script = string.Join(" ", options.Positionals);
						if (string.IsNullOrWhiteSpace(script))
						{
							Console.Error.WriteLine("error: lua requires a script, e.g. lua \"return UnitName('player')\"");
							return 2;
						}
						return Forward(options, client, "lua", new JsonObject { ["script"] = script }, true);
					}

					case "shutdown":
						return Forward(options, client, "shutdown", null, true);

					case "serve":
					case "mcp":
						Console.Error.WriteLine($"error: '{command}' must be the first argument, e.g. CopilotBuddy.exe {command}");
						return 2;

					default:
						Console.Error.WriteLine($"error: unknown command '{command}'");
						Console.Error.WriteLine("Run 'CopilotBuddy.exe help' for usage.");
						return 2;
				}
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine("error: " + ex.Message);
				return 1;
			}
		}

		private static int Move(HostOptions options, ControlClient client)
		{
			if (options.Positionals.Count < 3)
			{
				Console.Error.WriteLine("error: move requires three numbers: move <x> <y> <z>");
				return 2;
			}

			if (!double.TryParse(options.Positionals[0], out double x)
				|| !double.TryParse(options.Positionals[1], out double y)
				|| !double.TryParse(options.Positionals[2], out double z))
			{
				Console.Error.WriteLine("error: x, y and z must be numeric");
				return 2;
			}

			return Forward(options, client, "move", new JsonObject { ["x"] = x, ["y"] = y, ["z"] = z }, true);
		}

		private static int Forward(HostOptions options, ControlClient client, string command, JsonObject? args, bool allowSpawn)
		{
			if (allowSpawn)
			{
				if (!client.IsHostRunning())
				{
					if (options.NoSpawn)
						throw new InvalidOperationException("host is not running (use 'CopilotBuddy.exe serve' to start it)");

					Console.Error.WriteLine("Starting headless host...");
					if (!HostLauncher.EnsureRunning(options.PipeName))
					{
						throw new InvalidOperationException(
							"failed to start the host. Make sure WoW 3.3.5a is logged in and CopilotBuddy runs as administrator.");
					}
				}
			}
			else if (!client.IsHostRunning())
			{
				throw new InvalidOperationException("host is not running (start it with 'CopilotBuddy.exe serve')");
			}

			ControlResponse response = client.Send(command, args, options.TimeoutMs);
			return Print(options, command, response);
		}

		private static int Print(HostOptions options, string command, ControlResponse response)
		{
			if (!response.Ok)
			{
				Console.Error.WriteLine("error: " + response.Error);
				if (options.Json)
					Console.WriteLine(response.ToJson());
				return 1;
			}

			if (options.Json || !(response.Data is JsonObject data))
			{
				Console.WriteLine(response.Data?.ToJsonString() ?? "{}");
				return 0;
			}

			switch (command)
			{
				case "status":
					PrintStatus(data);
					break;

				case "bots":
					PrintBots(data);
					break;

				case "logs":
					PrintLogs(data);
					break;

				default:
					Console.WriteLine(data.ToJsonString());
					break;
			}

			return 0;
		}

		private static void PrintStatus(JsonObject data)
		{
			bool attached = GetBool(data, "attached");
			int pid = GetInt(data, "wowPid");

			Console.WriteLine("attached : {0}{1}", attached ? "yes" : "no", attached && pid != 0 ? $" (pid {pid})" : string.Empty);
			Console.WriteLine("in-game  : {0}", GetBool(data, "inGame") ? "yes" : "no");
			Console.WriteLine("navmesh  : {0}", GetBool(data, "navLoaded") ? "loaded" : "not loaded");

			if (data["character"] is JsonObject character)
			{
				Console.WriteLine("character: {0} — level {1} {2} {3}",
					GetString(character, "name"),
					GetString(character, "level"),
					GetString(character, "race"),
					GetString(character, "class"));
				Console.WriteLine("zone     : {0} (map {1})", GetString(character, "zone"), GetString(character, "mapId"));

				if (character["location"] is JsonObject location)
				{
					Console.WriteLine("position : {0:F1}, {1:F1}, {2:F1}",
						GetDouble(location, "x"),
						GetDouble(location, "y"),
						GetDouble(location, "z"));
				}

				Console.WriteLine("health   : {0}/{1}", GetString(character, "health"), GetString(character, "maxHealth"));
			}

			if (data["bot"] is JsonObject bot)
			{
				Console.WriteLine("bot      : {0} [{1}] paused={2}",
					GetString(bot, "current"),
					GetString(bot, "state"),
					GetBool(bot, "paused") ? "yes" : "no");
				Console.WriteLine("goal     : {0}", GetString(bot, "goal"));
				Console.WriteLine("activity : {0}", GetString(bot, "status"));
			}

			if (data["stats"] is JsonObject stats)
			{
				Console.WriteLine("stats    : kills {0}  loots {1}  deaths {2}  xp/h {3:F0}  session {4}s",
					GetString(stats, "mobsKilled"),
					GetString(stats, "loots"),
					GetString(stats, "deaths"),
					GetDouble(stats, "xpPerHour"),
					GetString(stats, "sessionSeconds"));
			}
		}

		private static void PrintBots(JsonObject data)
		{
			Console.WriteLine("current: {0}", GetString(data, "current"));
			if (data["bots"] is not JsonArray bots)
				return;

			foreach (JsonNode? node in bots)
			{
				if (node is not JsonObject bot)
					continue;

				Console.WriteLine("  {0}{1}{2}",
					GetString(bot, "name"),
					GetBool(bot, "isCurrent") ? "  (current)" : string.Empty,
					GetBool(bot, "requiresProfile") ? "  [requires profile]" : string.Empty);
			}
		}

		private static void PrintLogs(JsonObject data)
		{
			if (data["entries"] is not JsonArray entries)
				return;

			foreach (JsonNode? node in entries)
			{
				if (node is not JsonObject entry)
					continue;

				Console.WriteLine("[{0}] [{1}] {2}",
					GetString(entry, "time"),
					GetString(entry, "level"),
					GetString(entry, "message"));
			}
		}

		private static string? FirstPositional(HostOptions options) =>
			options.Positionals.Count > 0 ? options.Positionals[0] : null;

		private static string GetString(JsonObject obj, string name) => obj[name]?.ToString() ?? string.Empty;

		private static bool GetBool(JsonObject obj, string name)
		{
			try { return obj[name]?.GetValue<bool>() ?? false; }
			catch { return false; }
		}

		private static int GetInt(JsonObject obj, string name)
		{
			try { return obj[name]?.GetValue<int>() ?? 0; }
			catch { return 0; }
		}

		private static double GetDouble(JsonObject obj, string name)
		{
			try { return obj[name]?.GetValue<double>() ?? 0; }
			catch { return 0; }
		}
	}
}
