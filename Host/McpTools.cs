using System.Text.Json.Nodes;

namespace CopilotBuddy.Host
{
	internal sealed class McpTool
	{
		public McpTool(string name, string description, JsonObject inputSchema, string command)
		{
			Name = name;
			Description = description;
			InputSchema = inputSchema;
			Command = command;
		}

		public string Name { get; }
		public string Description { get; }
		public JsonObject InputSchema { get; }

		/// <summary>Control-channel command this tool maps to.</summary>
		public string Command { get; }
	}

	/// <summary>MCP tool catalogue exposed by "CopilotBuddy.exe mcp".</summary>
	internal static class McpTools
	{
		private static readonly McpTool[] All =
		{
			new McpTool(
				"cb_status",
				"获取当前状态：是否已附着 WoW、角色/等级/职业/地图/坐标、当前 Bot 与运行状态、挂机统计。",
				Schema(),
				"status"),

			new McpTool(
				"cb_bots",
				"列出可用的 Bot 名称，以及当前选中的 Bot。",
				Schema(),
				"bots"),

			new McpTool(
				"cb_select_bot",
				"选择一个 Bot（如 Questing、Grind、Battlegrounds、Party Bot）。名称支持模糊匹配。",
				Schema(("name", "string", "Bot 名称或其中一段，例如 Questing", true)),
				"select-bot"),

			new McpTool(
				"cb_start",
				"开始按当前 Bot 运行。可同时指定 Bot 与 profile 路径。",
				Schema(
					("bot", "string", "可选：Bot 名称，会先切换再启动", false),
					("profile", "string", "可选：profile 文件绝对路径", false)),
				"start"),

			new McpTool(
				"cb_stop",
				"停止 Bot（导航与战斗动作停止，宿主与 WoW 保持运行）。",
				Schema(("timeoutMs", "integer", "等待停止的超时毫秒数，默认 10000", false)),
				"stop"),

			new McpTool(
				"cb_pause",
				"暂停 Bot tick，不退出 Bot。",
				Schema(),
				"pause"),

			new McpTool(
				"cb_resume",
				"恢复被暂停的 Bot。",
				Schema(),
				"resume"),

			new McpTool(
				"cb_load_profile",
				"加载 profile（任务/采集/副本路线等）文件。",
				Schema(("path", "string", "profile 文件绝对路径", true)),
				"load-profile"),

			new McpTool(
				"cb_move_to",
				"让角色向指定世界坐标移动（点击移动，客户端自行寻路）。Bot 运行中时以其自身导航为准。",
				Schema(
					("x", "number", "世界坐标 X", true),
					("y", "number", "世界坐标 Y", true),
					("z", "number", "世界坐标 Z", true)),
				"move"),

			new McpTool(
				"cb_move_stop",
				"立即停止所有移动（点击移动与键盘移动）。",
				Schema(),
				"stopmove"),

			new McpTool(
				"cb_lua",
				"在游戏内执行一段 Lua 并返回结果，例如 return UnitName('player')。",
				Schema(("script", "string", "要执行的 Lua 代码", true)),
				"lua"),

			new McpTool(
				"cb_logs",
				"读取最近的日志行，用于诊断。",
				Schema(("count", "integer", "返回的最近行数，默认 50", false)),
				"logs"),

			new McpTool(
				"cb_shutdown",
				"关闭宿主进程：停止 Bot、释放 WoW 附着并退出。",
				Schema(),
				"shutdown"),
		};

		public static JsonArray List()
		{
			var tools = new JsonArray();
			foreach (McpTool tool in All)
			{
				tools.Add(new JsonObject
				{
					["name"] = tool.Name,
					["description"] = tool.Description,
					["inputSchema"] = tool.InputSchema.DeepClone(),
				});
			}

			return tools;
		}

		public static McpTool? Find(string name) => All.FirstOrDefault(tool => tool.Name == name);

		private static JsonObject Schema(params (string Name, string Type, string Description, bool Required)[] properties)
		{
			var props = new JsonObject();
			var required = new JsonArray();

			foreach ((string name, string type, string description, bool isRequired) in properties)
			{
				props[name] = new JsonObject
				{
					["type"] = type,
					["description"] = description,
				};

				if (isRequired)
					required.Add(name);
			}

			var schema = new JsonObject
			{
				["type"] = "object",
				["properties"] = props,
				["additionalProperties"] = false,
			};

			if (required.Count > 0)
				schema["required"] = required;

			return schema;
		}
	}
}
