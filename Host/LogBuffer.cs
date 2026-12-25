using System.Collections.Concurrent;
using System.IO;
using System.Text.Json.Nodes;
using Styx.Helpers;

namespace CopilotBuddy.Host
{
	/// <summary>
	/// Keeps the most recent log lines in memory so CLI / HTTP / MCP callers can read them,
	/// and optionally mirrors them to a console or stderr stream.
	/// </summary>
	internal static class LogBuffer
	{
		private const int Capacity = 1000;

		private static readonly ConcurrentQueue<JsonObject> _entries = new ConcurrentQueue<JsonObject>();
		private static readonly object _echoLock = new object();
		private static bool _installed;
		private static TextWriter? _echo;

		/// <summary>Attaches the buffer to the logging pipeline. Safe to call more than once.</summary>
		public static void Install(TextWriter? echo)
		{
			_echo = echo;
			if (_installed)
				return;

			_installed = true;
			Logging.OnMessageLogged += OnMessageLogged;
		}

		private static void OnMessageLogged(LogLevel level, string message)
		{
			_entries.Enqueue(new JsonObject
			{
				["time"] = DateTime.Now.ToString("HH:mm:ss"),
				["level"] = level.ToString(),
				["message"] = message,
			});

			while (_entries.Count > Capacity && _entries.TryDequeue(out _))
			{
			}

			TextWriter? echo = _echo;
			if (echo == null)
				return;

			lock (_echoLock)
			{
				try { echo.WriteLine("[{0}] {1}", level, message); }
				catch { /* console gone — ignore */ }
			}
		}

		/// <summary>Returns the newest <paramref name="count"/> entries (count &lt;= 0 = all).</summary>
		public static JsonArray Snapshot(int count)
		{
			JsonObject[] all = _entries.ToArray();
			if (count > 0 && all.Length > count)
				all = all.Skip(all.Length - count).ToArray();

			var result = new JsonArray();
			foreach (JsonObject entry in all)
				result.Add(entry.DeepClone());
			return result;
		}
	}
}
