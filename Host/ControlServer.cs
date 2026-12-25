using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CopilotBuddy.Host
{
	/// <summary>
	/// Named-pipe server that exposes <see cref="BotController"/> to CLI / MCP clients.
	/// Wire format: one JSON request per line, one JSON response per line.
	/// </summary>
	internal sealed class ControlServer : IDisposable
	{
		private const int MaxInstances = 8;

		private readonly string _pipeName;
		private readonly BotController _controller;
		private readonly CancellationTokenSource _cts = new CancellationTokenSource();

		public ControlServer(string pipeName, BotController controller)
		{
			_pipeName = pipeName;
			_controller = controller;
		}

		public void Start()
		{
			_ = Task.Run(AcceptLoopAsync);
		}

		private async Task AcceptLoopAsync()
		{
			while (!_cts.IsCancellationRequested)
			{
				NamedPipeServerStream? server = null;
				try
				{
					server = new NamedPipeServerStream(
						_pipeName,
						PipeDirection.InOut,
						MaxInstances,
						PipeTransmissionMode.Byte,
						PipeOptions.Asynchronous);

					await server.WaitForConnectionAsync(_cts.Token);
				}
				catch (OperationCanceledException)
				{
					server?.Dispose();
					break;
				}
				catch (Exception)
				{
					server?.Dispose();
					if (_cts.IsCancellationRequested)
						break;
					await Task.Delay(200);
					continue;
				}

				_ = Task.Run(() => HandleClientAsync(server));
			}
		}

		private async Task HandleClientAsync(NamedPipeServerStream pipe)
		{
			using (pipe)
			{
				try
				{
					using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, true);
					using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };

					string? line;
					while (!_cts.IsCancellationRequested && (line = await reader.ReadLineAsync()) != null)
					{
						if (string.IsNullOrWhiteSpace(line))
							continue;

						string response = _controller.ExecuteRaw(line);
						await writer.WriteLineAsync(response);
					}
				}
				catch (Exception)
				{
					// client disconnected mid-request — nothing to report
				}
			}
		}

		public void Dispose()
		{
			_cts.Cancel();
			_cts.Dispose();
		}
	}

	/// <summary>Client side of the control channel. One connection per command.</summary>
	internal sealed class ControlClient
	{
		private readonly string _pipeName;

		public ControlClient(string pipeName)
		{
			_pipeName = pipeName;
		}

		public bool IsHostRunning(int timeoutMs = 250)
		{
			try
			{
				using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.None);
				pipe.Connect(timeoutMs);
				return pipe.IsConnected;
			}
			catch
			{
				return false;
			}
		}

		public ControlResponse Send(string cmd, JsonObject? args = null, int timeoutMs = 60000)
		{
			using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.None);
			pipe.Connect(5000);

			using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, true);
			using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };

			var request = new ControlRequest { Id = 1, Cmd = cmd, Args = args };
			writer.WriteLine(JsonSerializer.Serialize(request, Protocol.JsonOptions));

			Task<string?> readTask = reader.ReadLineAsync();
			if (!readTask.Wait(timeoutMs))
				throw new TimeoutException($"control command '{cmd}' timed out after {timeoutMs} ms");

			string? line = readTask.Result;
			if (line == null)
				throw new IOException("control channel closed before a response was received");

			return JsonSerializer.Deserialize<ControlResponse>(line, Protocol.JsonOptions)
				?? ControlResponse.Failure(0, "empty response from host");
		}
	}
}
