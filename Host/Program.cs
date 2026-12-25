namespace CopilotBuddy.Host
{
	/// <summary>
	/// Single entry point. CopilotBuddy is headless: no window is ever created.
	///   serve    — long-running host (attaches to WoW, owns the control channel)
	///   mcp      — MCP server over stdio, proxies tool calls to the host
	///   &lt;cmd&gt;    — CLI client (status/start/stop/move/...)
	/// </summary>
	public static class Program
	{
		public const string Version = "1.6.7.7";

		[STAThread]
		public static int Main(string[] args)
		{
			// Chinese help/log text must render correctly in cmd / PowerShell.
			try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }

			if (args.Length == 0)
			{
				PrintHelp();
				return 2;
			}

			string command = args[0].ToLowerInvariant();
			string[] rest = args.Skip(1).ToArray();

			try
			{
				switch (command)
				{
					case "help":
					case "--help":
					case "-h":
						PrintHelp();
						return 0;

					case "version":
					case "--version":
						Console.WriteLine("CopilotBuddy {0}", Version);
						return 0;

					case "serve":
						return HeadlessHost.Run(HostOptions.Parse(rest));

					case "mcp":
						return McpServer.Run(HostOptions.Parse(rest));

					default:
						return CliCommands.Run(command, rest);
				}
			}
			catch (Exception ex)
			{
				Console.Error.WriteLine("error: " + ex.Message);
				return 1;
			}
		}

		private static void PrintHelp()
		{
			Console.WriteLine("CopilotBuddy {0} — headless host / CLI / MCP", Version);
			Console.WriteLine();
			Console.WriteLine("用法:");
			Console.WriteLine("  CopilotBuddy.exe serve [options]      启动常驻宿主（附着 WoW，无界面）");
			Console.WriteLine("  CopilotBuddy.exe mcp   [options]      以 stdio 提供 MCP 服务（给 AI 工具直接调用）");
			Console.WriteLine("  CopilotBuddy.exe <command> [options]  向已运行的宿主发送命令");
			Console.WriteLine();
			Console.WriteLine("命令:");
			Console.WriteLine("  status                                宿主 / 角色 / Bot 状态");
			Console.WriteLine("  bots                                  可用 Bot 列表");
			Console.WriteLine("  start [--bot=名称] [--profile=路径]   启动 Bot");
			Console.WriteLine("  stop | pause | resume                 停止 / 暂停 / 恢复");
			Console.WriteLine("  select-bot <名称>                     切换 Bot（支持模糊匹配）");
			Console.WriteLine("  load-profile <路径>                   加载 profile");
			Console.WriteLine("  move <x> <y> <z>                      移动到世界坐标（点击移动）");
			Console.WriteLine("  stopmove                              立即停止移动");
			Console.WriteLine("  lua <脚本>                            在游戏内执行 Lua");
			Console.WriteLine("  logs [--count=50]                     查看最近日志");
			Console.WriteLine("  shutdown                              关闭宿主并释放 WoW 附着");
			Console.WriteLine();
			Console.WriteLine("选项:");
			Console.WriteLine("  --pid=<id>           指定 WoW 进程（默认自动探测 12340 客户端）");
			Console.WriteLine("  --pipe=<名称>        控制管道名（默认 CopilotBuddy.Control）");
			Console.WriteLine("  --http=<host:port>   本地 HTTP API（默认 127.0.0.1:8730，off 关闭）");
			Console.WriteLine("  --bot=<名称>         宿主启动后选择 Bot");
			Console.WriteLine("  --profile=<路径>     宿主启动后加载 profile");
			Console.WriteLine("  --autostart          宿主启动后立即运行 Bot");
			Console.WriteLine("  --plugins=all|a,b    启用插件（默认不加载插件）");
			Console.WriteLine("  --no-attach          只开控制通道，不附着 WoW（协议自测用）");
			Console.WriteLine("  --json               CLI 输出原始 JSON");
			Console.WriteLine("  --no-spawn           CLI 不自动拉起宿主");
			Console.WriteLine("  --timeout=<毫秒>     命令超时（默认 60000）");
			Console.WriteLine();
			Console.WriteLine("示例:");
			Console.WriteLine("  CopilotBuddy.exe serve --bot=Questing --profile=\"C:\\profiles\\1-80.xml\" --autostart");
			Console.WriteLine("  CopilotBuddy.exe status");
			Console.WriteLine("  CopilotBuddy.exe lua \"return UnitName('player')\"");
			Console.WriteLine("  curl http://127.0.0.1:8730/status");
			Console.WriteLine("  curl -X POST http://127.0.0.1:8730/start -d \"{\\\"bot\\\":\\\"Questing\\\"}\"");
			Console.WriteLine();
			Console.WriteLine("MCP 配置（Trae / Claude Desktop / Cursor）:");
			Console.WriteLine("  {\"mcpServers\":{\"copilotbuddy\":{");
			Console.WriteLine("      \"command\":\"D:\\\\path\\\\CopilotBuddy.exe\",");
			Console.WriteLine("      \"args\":[\"mcp\"]}}}");
			Console.WriteLine();
			Console.WriteLine("注意: 需要管理员权限（app.manifest requireAdministrator），且 WoW 3.3.5a 已登录角色。");
		}
	}
}
