using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CopilotBuddy.Host
{
	/// <summary>
	/// MCP server over stdio (newline-delimited JSON-RPC 2.0).
	/// Supported: initialize, ping, tools/list, tools/call, resources/list, prompts/list.
	/// The MCP process is a thin client: all state lives in the headless host, which is
	/// started on demand if it is not already running.
	/// </summary>
	internal sealed class McpServer
	{
		private readonly HostOptions _options;
		private readonly ControlClient _client;
		private readonly StreamReader _stdin;
		private readonly Stream _stdout;
		private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);

		private McpServer(HostOptions options, StreamReader stdin, Stream stdout)
		{
			_options = options;
			_client = new ControlClient(options.PipeName);
			_stdin = stdin;
			_stdout = stdout;
		}

		public static int Run(HostOptions options)
		{
			LogBuffer.Install(Console.Error);

			var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
			Stream stdout = Console.OpenStandardOutput();

			// stdout is the JSON-RPC transport: nothing else may write to it.
			Console.SetOut(TextWriter.Null);

			var server = new McpServer(options, stdin, stdout);
			return server.RunAsync().GetAwaiter().GetResult();
		}

		private async Task<int> RunAsync()
		{
			string? line;
			while ((line = await _stdin.ReadLineAsync()) != null)
			{
				if (string.IsNullOrWhiteSpace(line))
					continue;

				JsonObject? message = null;
				try { message = JsonNode.Parse(line) as JsonObject; }
				catch { /* reported below */ }

				if (message == null)
				{
					await WriteMessageAsync(new JsonObject
					{
						["jsonrpc"] = "2.0",
						["id"] = null,
						["error"] = JsonRpcError(-32700, "parse error"),
					});
					continue;
				}

				JsonNode? idNode = message["id"];
				string method = message["method"]?.GetValue<string>() ?? string.Empty;
				JsonObject? parameters = message["params"] as JsonObject;

				// Notifications (no id) never get a response.
				if (idNode == null)
					continue;

				JsonNode? result = null;
				JsonObject? error = null;

				switch (method)
				{
					case "initialize":
						result = BuildInitializeResult(parameters);
						break;

					case "ping":
						result = new JsonObject();
						break;

					case "tools/list":
						result = new JsonObject { ["tools"] = McpTools.List() };
						break;

					case "tools/call":
						(result, error) = await CallToolAsync(parameters);
						break;

					case "resources/list":
						result = new JsonObject { ["resources"] = new JsonArray() };
						break;

					case "prompts/list":
						result = new JsonObject { ["prompts"] = new JsonArray() };
						break;

					default:
						error = JsonRpcError(-32601, "method not found: " + method);
						break;
				}

				var reply = new JsonObject
				{
					["jsonrpc"] = "2.0",
					["id"] = idNode.DeepClone(),
				};

				if (error != null)
					reply["error"] = error;
				else
					reply["result"] = result;

				await WriteMessageAsync(reply);
			}

			return 0;
		}

		private static JsonObject BuildInitializeResult(JsonObject? parameters)
		{
			string protocolVersion = "2025-06-18";

			if (parameters?["protocolVersion"] is JsonValue requested
				&& requested.TryGetValue(out string? version)
				&& !string.IsNullOrWhiteSpace(version))
			{
				protocolVersion = version!;
			}

			return new JsonObject
			{
				["protocolVersion"] = protocolVersion,
				["capabilities"] = new JsonObject
				{
					["tools"] = new JsonObject { ["listChanged"] = false },
				},
				["serverInfo"] = new JsonObject
				{
					["name"] = "copilotbuddy",
					["version"] = Program.Version,
				},
				["instructions"] =
					"CopilotBuddy 控制 WoW 3.3.5a 客户端。先用 cb_status 查看是否附着与当前 Bot，"
					+ "再用 cb_select_bot / cb_start / cb_stop 控制运行；cb_lua 可直接执行游戏内 Lua 做精细操作。"
					+ "宿主需以管理员权限运行，且 WoW 已登录。",
			};
		}

		private async Task<(JsonObject? Result, JsonObject? Error)> CallToolAsync(JsonObject? parameters)
		{
			string toolName = parameters?["name"]?.GetValue<string>() ?? string.Empty;
			JsonObject arguments = parameters?["arguments"] as JsonObject ?? new JsonObject();

			McpTool? tool = McpTools.Find(toolName);
			if (tool == null)
				return (null, JsonRpcError(-32602, "unknown tool: " + toolName));

			try
			{
				if (!_client.IsHostRunning() && !HostLauncher.EnsureRunning(_options.PipeName))
				{
					throw new InvalidOperationException(
						"CopilotBuddy 宿主未运行且自动启动失败。请先以管理员身份运行 'CopilotBuddy.exe serve'，"
						+ "并确认 WoW 3.3.5a 已登录角色。");
				}

				int timeoutMs = tool.Command is "start" or "stop" ? 180000 : _options.TimeoutMs;
				ControlResponse response = _client.Send(tool.Command, arguments, timeoutMs);

				string text = response.Ok
					? response.Data?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "{}"
					: "error: " + response.Error;

				return (new JsonObject
				{
					["content"] = new JsonArray
					{
						new JsonObject { ["type"] = "text", ["text"] = text },
					},
					["isError"] = !response.Ok,
				}, null);
			}
			catch (Exception ex)
			{
				return (new JsonObject
				{
					["content"] = new JsonArray
					{
						new JsonObject { ["type"] = "text", ["text"] = "error: " + ex.Message },
					},
					["isError"] = true,
				}, null);
			}
		}

		private static JsonObject JsonRpcError(int code, string message) =>
			new JsonObject { ["code"] = code, ["message"] = message };

		private async Task WriteMessageAsync(JsonObject message)
		{
			byte[] payload = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");

			await _writeLock.WaitAsync();
			try
			{
				await _stdout.WriteAsync(payload);
				await _stdout.FlushAsync();
			}
			finally
			{
				_writeLock.Release();
			}
		}
	}
}
