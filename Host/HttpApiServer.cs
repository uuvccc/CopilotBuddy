using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace CopilotBuddy.Host
{
	/// <summary>
	/// Minimal HTTP/1.1 JSON API bound to localhost. Implemented on a raw TcpListener
	/// on purpose: HttpListener needs a URL ACL for non-admin users, TcpListener does not.
	///
	/// GET  /status /bots /logs /ping
	/// POST /start /stop /pause /resume /select-bot /load-profile /move /stopmove /lua /shutdown
	/// </summary>
	internal sealed class HttpApiServer : IDisposable
	{
		private readonly TcpListener _listener;
		private readonly BotController _controller;
		private readonly CancellationTokenSource _cts = new CancellationTokenSource();

		public string Url { get; }

		private HttpApiServer(TcpListener listener, BotController controller, string url)
		{
			_listener = listener;
			_controller = controller;
			Url = url;
		}

		public static HttpApiServer Start(string endpoint, BotController controller)
		{
			string[] parts = endpoint.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (parts.Length != 2)
				throw new ArgumentException("endpoint must be host:port, e.g. 127.0.0.1:8730");

			if (!IPAddress.TryParse(parts[0], out IPAddress? address))
				throw new ArgumentException("invalid IPv4 address: " + parts[0]);

			if (!int.TryParse(parts[1], out int port) || port < 1 || port > 65535)
				throw new ArgumentException("invalid port: " + parts[1]);

			var listener = new TcpListener(address, port);
			listener.Start();

			var server = new HttpApiServer(listener, controller, $"http://{parts[0]}:{port}/");
			_ = server.AcceptLoopAsync();
			return server;
		}

		private async Task AcceptLoopAsync()
		{
			while (!_cts.IsCancellationRequested)
			{
				TcpClient client;
				try
				{
					client = await _listener.AcceptTcpClientAsync(_cts.Token);
				}
				catch (OperationCanceledException) { break; }
				catch (ObjectDisposedException) { break; }
				catch (SocketException) { continue; }

				_ = Task.Run(() => HandleClientAsync(client));
			}
		}

		private async Task HandleClientAsync(TcpClient client)
		{
			using (client)
			{
				try
				{
					NetworkStream stream = client.GetStream();
					Request? request = await ReadRequestAsync(stream, _cts.Token);
					if (request == null)
						return;

					if (!TryResolveCommand(request, out string command, out JsonObject args))
					{
						await WriteResponseAsync(stream, 404, ControlResponse.Failure(0, "not found: " + request.Path));
						return;
					}

					ControlResponse response = _controller.Execute(new ControlRequest { Id = 1, Cmd = command, Args = args });
					await WriteResponseAsync(stream, response.Ok ? 200 : 400, response);
				}
				catch (Exception ex)
				{
					try
					{
						await WriteResponseAsync(client.GetStream(), 500, ControlResponse.Failure(0, ex.Message));
					}
					catch { /* client already gone */ }
				}
			}
		}

		private static bool TryResolveCommand(Request request, out string command, out JsonObject args)
		{
			command = string.Empty;
			args = new JsonObject();

			string path = request.Path.TrimEnd('/').ToLowerInvariant();

			if (request.Method == "GET")
			{
				switch (path)
				{
					case "":
					case "/status": command = "status"; break;
					case "/bots": command = "bots"; break;
					case "/ping": command = "ping"; break;
					case "/logs":
						command = "logs";
						if (int.TryParse(GetQueryValue(request.Query, "count"), out int count) && count > 0)
							args["count"] = count;
						break;
					default: return false;
				}

				return true;
			}

			if (request.Method != "POST")
				return false;

			switch (path)
			{
				case "/start": command = "start"; break;
				case "/stop": command = "stop"; break;
				case "/pause": command = "pause"; break;
				case "/resume": command = "resume"; break;
				case "/select-bot": command = "select-bot"; break;
				case "/load-profile": command = "load-profile"; break;
				case "/move": command = "move"; break;
				case "/stopmove": command = "stopmove"; break;
				case "/lua": command = "lua"; break;
				case "/shutdown": command = "shutdown"; break;
				default: return false;
			}

			if (!string.IsNullOrWhiteSpace(request.Body))
			{
				try
				{
					if (JsonNode.Parse(request.Body) is JsonObject body)
						args = body;
				}
				catch
				{
					return false;
				}
			}

			// Allow simple queries like /move?x=1&y=2&z=3 for hand testing.
			foreach (string pair in request.Query.Split('&', StringSplitOptions.RemoveEmptyEntries))
			{
				int eq = pair.IndexOf('=');
				if (eq <= 0)
					continue;

				string key = pair.Substring(0, eq);
				string value = Uri.UnescapeDataString(pair.Substring(eq + 1));

				if (double.TryParse(value, out double number))
					args[key] = number;
				else
					args[key] = value;
			}

			return true;
		}

		private static string GetQueryValue(string query, string name)
		{
			foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
			{
				int eq = pair.IndexOf('=');
				if (eq > 0 && pair.Substring(0, eq).Equals(name, StringComparison.OrdinalIgnoreCase))
					return pair.Substring(eq + 1);
			}

			return string.Empty;
		}

		private sealed class Request
		{
			public string Method = string.Empty;
			public string Path = string.Empty;
			public string Query = string.Empty;
			public string Body = string.Empty;
		}

		private static async Task<Request?> ReadRequestAsync(NetworkStream stream, CancellationToken token)
		{
			var buffer = new byte[4096];
			var received = new MemoryStream();
			int headerEnd = -1;

			while (headerEnd < 0)
			{
				int read = await stream.ReadAsync(buffer.AsMemory(), token);
				if (read <= 0)
					return null;

				received.Write(buffer, 0, read);
				if (received.Length > 262144)
					return null;

				headerEnd = FindHeaderEnd(received.GetBuffer(), (int)received.Length);
			}

			byte[] data = received.GetBuffer();
			string headerText = Encoding.ASCII.GetString(data, 0, headerEnd);

			int contentLength = 0;
			foreach (string line in headerText.Split("\r\n"))
			{
				if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
					int.TryParse(line.Substring("Content-Length:".Length).Trim(), out contentLength);
			}

			int bodyStart = headerEnd + 4;
			int have = (int)received.Length - bodyStart;

			while (have < contentLength)
			{
				int read = await stream.ReadAsync(buffer.AsMemory(), token);
				if (read <= 0)
					break;

				received.Write(buffer, 0, read);
				have += read;
			}

			string body = string.Empty;
			if (contentLength > 0 && have > 0)
			{
				byte[] all = received.GetBuffer();
				body = Encoding.UTF8.GetString(all, bodyStart, Math.Min(contentLength, have));
			}

			string[] lines = headerText.Split("\r\n");
			string[] requestLine = lines[0].Split(' ');
			if (requestLine.Length < 2)
				return null;

			string target = requestLine[1];
			string path = target;
			string query = string.Empty;
			int questionMark = target.IndexOf('?');
			if (questionMark >= 0)
			{
				path = target.Substring(0, questionMark);
				query = target.Substring(questionMark + 1);
			}

			return new Request
			{
				Method = requestLine[0].ToUpperInvariant(),
				Path = path,
				Query = query,
				Body = body,
			};
		}

		private static int FindHeaderEnd(byte[] data, int length)
		{
			for (int i = 0; i + 3 < length; i++)
			{
				if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
					return i;
			}

			return -1;
		}

		private static async Task WriteResponseAsync(NetworkStream stream, int statusCode, ControlResponse response)
		{
			byte[] payload = Encoding.UTF8.GetBytes(response.ToJson());
			string statusText = statusCode == 200 ? "OK" : statusCode == 404 ? "Not Found" : statusCode == 500 ? "Internal Server Error" : "Bad Request";

			string head =
				$"HTTP/1.1 {statusCode} {statusText}\r\n" +
				"Content-Type: application/json; charset=utf-8\r\n" +
				$"Content-Length: {payload.Length}\r\n" +
				"Connection: close\r\n\r\n";

			byte[] headBytes = Encoding.ASCII.GetBytes(head);
			await stream.WriteAsync(headBytes);
			await stream.WriteAsync(payload);
			await stream.FlushAsync();
		}

		public void Dispose()
		{
			_cts.Cancel();
			try { _listener.Stop(); } catch { }
			_cts.Dispose();
		}
	}
}
