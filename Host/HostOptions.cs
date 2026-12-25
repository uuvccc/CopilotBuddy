namespace CopilotBuddy.Host
{
	/// <summary>
	/// Command-line options shared by the headless host, the CLI client and the MCP server.
	/// Only "--key=value" and "--flag" forms are parsed; bare tokens go to <see cref="Positionals"/>.
	/// </summary>
	internal sealed class HostOptions
	{
		public const string DefaultPipeName = "CopilotBuddy.Control";
		public const string DefaultHttpEndpoint = "127.0.0.1:8730";

		/// <summary>WoW process id to attach to. 0 = auto-detect.</summary>
		public int Pid { get; private set; }

		/// <summary>Base name of the named pipe used for the control channel.</summary>
		public string PipeName { get; private set; } = DefaultPipeName;

		/// <summary>HTTP endpoint (host:port) or null when disabled.</summary>
		public string? HttpEndpoint { get; private set; } = DefaultHttpEndpoint;

		public string? BotName { get; private set; }
		public string? ProfilePath { get; private set; }

		/// <summary>Start the bot right after the host is initialized.</summary>
		public bool AutoStart { get; private set; }

		/// <summary>Open the control channel without attaching to WoW (for protocol testing).</summary>
		public bool NoAttach { get; private set; }

		/// <summary>Client flag: print raw JSON instead of human-readable text.</summary>
		public bool Json { get; private set; }

		/// <summary>Client flag: never spawn a host process automatically.</summary>
		public bool NoSpawn { get; private set; }

		/// <summary>Client command timeout in milliseconds.</summary>
		public int TimeoutMs { get; private set; } = 60000;

		/// <summary>Number of log lines requested by the "logs" command.</summary>
		public int LogCount { get; private set; } = 50;

		/// <summary>Plugins to enable. "all" = previously enabled plugins from CharacterSettings.</summary>
		public string[] Plugins { get; private set; } = Array.Empty<string>();

		public List<string> Positionals { get; } = new List<string>();

		public string PipeFullName => @"\\.\pipe\" + PipeName;

		public static HostOptions Parse(IEnumerable<string> args)
		{
			var options = new HostOptions();

			foreach (string raw in args)
			{
				if (string.IsNullOrWhiteSpace(raw))
					continue;

				if (!raw.StartsWith("--", StringComparison.Ordinal))
				{
					options.Positionals.Add(raw);
					continue;
				}

				string key;
				string value = string.Empty;
				int eq = raw.IndexOf('=');
				if (eq >= 0)
				{
					key = raw.Substring(2, eq - 2);
					value = raw.Substring(eq + 1);
				}
				else
				{
					key = raw.Substring(2);
				}

				switch (key.ToLowerInvariant())
				{
					case "pid":
						if (int.TryParse(value, out int pid))
							options.Pid = pid;
						break;

					case "pipe":
						if (!string.IsNullOrWhiteSpace(value))
							options.PipeName = value.Trim();
						break;

					case "http":
						options.HttpEndpoint = string.Equals(value, "off", StringComparison.OrdinalIgnoreCase)
							? null
							: value;
						break;

					case "bot":
						options.BotName = value;
						break;

					case "profile":
						options.ProfilePath = value;
						break;

					case "autostart":
						options.AutoStart = true;
						break;

					case "no-attach":
						options.NoAttach = true;
						break;

					case "json":
						options.Json = true;
						break;

					case "no-spawn":
						options.NoSpawn = true;
						break;

					case "timeout":
						if (int.TryParse(value, out int timeout) && timeout > 0)
							options.TimeoutMs = timeout;
						break;

					case "count":
						if (int.TryParse(value, out int count) && count > 0)
							options.LogCount = count;
						break;

					case "plugins":
						options.Plugins = string.IsNullOrWhiteSpace(value)
							? Array.Empty<string>()
							: value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
						break;

					default:
						options.Positionals.Add(raw);
						break;
				}
			}

			return options;
		}
	}
}
