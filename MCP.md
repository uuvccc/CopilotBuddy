# MCP 服务接口

CopilotBuddy 通过 `CopilotBuddy.exe mcp` 提供标准 MCP（Model Context Protocol）服务，
让 Trae / Claude Desktop / Cursor 等 AI 客户端可以直接查询状态、启动/停止机器人、移动角色、执行 Lua。

实现位置：[Host/McpServer.cs](file:///d:/repo/CopilotBuddy/Host/McpServer.cs)（JSON-RPC 循环）、
[Host/McpTools.cs](file:///d:/repo/CopilotBuddy/Host/McpTools.cs)（工具目录）。

## 1. 进程模型

```
MCP 客户端  ──stdio(JSON-RPC)──▶  CopilotBuddy.exe mcp  ──命名管道──▶  常驻宿主(serve)
                                                             ├─ 附着 WoW 3.3.5a
                                                             └─ 本地 HTTP API(可选)
```

- `mcp` 进程本身**不附着游戏**，只做协议转换；真正的状态在宿主进程里。
- 首次 `tools/call` 时如果宿主没运行，会自动拉起
  `CopilotBuddy.exe serve --pipe=<名称> --detach`，最多等 45 秒。宿主启动失败
  （没开 WoW、不是管理员、没登录角色）时该次调用返回 `isError: true` 和中文原因。
- stdout 只输出 JSON-RPC，日志写入 stderr 与 `Logs/` 文件。

## 2. 传输与消息格式

- 传输：stdio，**一行一条 JSON**（newline-delimited JSON-RPC 2.0），UTF-8 无 BOM。
- 请求：`{"jsonrpc":"2.0","id":<任意>,"method":"...","params":{...}}`
- 通知（无 `id`）：不回复，例如 `notifications/initialized`。
- 支持的启动参数：`--pipe=<名称>`（默认 `CopilotBuddy.Control`）、`--timeout=<毫秒>`（默认 60000）。

## 3. 握手

请求：

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","clientInfo":{"name":"trae","version":"1.0"}}}
```

响应：

```json
{"jsonrpc":"2.0","id":1,"result":{
  "protocolVersion":"2025-06-18",
  "capabilities":{"tools":{"listChanged":false}},
  "serverInfo":{"name":"copilotbuddy","version":"1.6.7.7"},
  "instructions":"CopilotBuddy 控制 WoW 3.3.5a 客户端。先用 cb_status 查看是否附着与当前 Bot，再用 cb_select_bot / cb_start / cb_stop 控制运行；cb_lua 可直接执行游戏内 Lua 做精细操作。宿主需以管理员权限运行，且 WoW 已登录。"
}}
```

`protocolVersion` 会原样回显客户端请求的值，未提供时使用 `2025-06-18`。

## 4. 方法

| 方法 | 说明 |
|---|---|
| `initialize` | 握手，返回协议版本、能力与工具说明 |
| `ping` | 连通性探测，返回 `{}` |
| `tools/list` | 返回全部工具定义（`name` / `description` / `inputSchema`） |
| `tools/call` | 调用工具，`params = {name, arguments}` |
| `resources/list` | 返回空数组（未提供资源） |
| `prompts/list` | 返回空数组（未提供提示模板） |

未知方法返回 `-32601`；无法解析的行返回 `-32700`；未知工具名返回 `-32602`。

## 5. 工具清单

所有工具的 `inputSchema` 都是 `type: object` + `additionalProperties: false`。

| 工具 | 参数 | 作用 |
|---|---|---|
| `cb_status` | — | 附着状态、WoW PID、角色（等级/职业/种族/地图/坐标/血量）、Bot 状态与目标、挂机统计 |
| `cb_bots` | — | 可用 Bot 列表 + 当前选中项 |
| `cb_select_bot` | `name` (string, 必填) | 切换 Bot，支持名称片段匹配（如 `Questing`） |
| `cb_start` | `bot?` (string), `profile?` (string) | 可选先切 Bot / 载入 profile，然后 `TreeRoot.Start()` |
| `cb_stop` | `timeoutMs?` (integer, 默认 10000) | 停止 Bot 并等待其真正停下 |
| `cb_pause` | — | 暂停 tick（Bot 不退出） |
| `cb_resume` | — | 恢复暂停的 Bot |
| `cb_load_profile` | `path` (string, 必填) | 加载 profile 文件（绝对路径） |
| `cb_move_to` | `x`,`y`,`z` (number, 必填) | 点击移动（CTM）到世界坐标；Bot 运行中时以其自身导航为准 |
| `cb_move_stop` | — | 停止所有移动 |
| `cb_lua` | `script` (string, 必填) | 在游戏内执行 Lua，返回结果数组 |
| `cb_logs` | `count?` (integer, 默认 50) | 最近日志（宿主内存缓冲，最多 1000 条） |
| `cb_shutdown` | — | 停止 Bot、释放 WoW 附着并关闭宿主 |

命令超时：`start` / `stop` 为 180 秒，其余为启动参数 `--timeout`（默认 60 秒）。

## 6. 调用与返回

请求：

```json
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"cb_status","arguments":{}}}
```

成功响应（`text` 内是控制层返回的 JSON 字符串）：

```json
{"jsonrpc":"2.0","id":3,"result":{
  "content":[{"type":"text","text":"{\n  \"attached\": true,\n  \"wowPid\": 1234,\n  \"inGame\": true,\n  \"navLoaded\": true,\n  \"character\": {\"name\": \"Bob\", \"level\": 80, ...},\n  \"bot\": {\"current\": \"Questing\", \"state\": \"Running\", ...}\n}"}],
  "isError": false
}}
```

失败响应（协议层仍成功，业务错误放在 `isError`）：

```json
{"jsonrpc":"2.0","id":4,"result":{
  "content":[{"type":"text","text":"error: bot did not start: not in game, no profile, or a combat routine failed to load"}],
  "isError": true
}}
```

带参数示例：

```json
{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"cb_move_to","arguments":{"x":1234.5,"y":678.9,"z":90.1}}}
{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"cb_lua","arguments":{"script":"return UnitName('player')"}}}
```

## 7. 客户端配置

```json
{"mcpServers":{"copilotbuddy":{
  "command":"D:\\CopilotBuddy\\CopilotBuddy.exe",
  "args":["mcp"]
}}}
```

可选参数：`"args":["mcp","--pipe=CopilotBuddy.Control","--timeout=120000"]`。

宿主需管理员权限（`app.manifest` 为 `requireAdministrator`），因此 MCP 客户端进程最好同样以管理员身份运行，否则自动拉起会被 UAC 拦截。

## 8. 手动调试

宿主侧可先单独起一个不附着游戏的宿主，只验证协议：

```bash
CopilotBuddy.exe serve --no-attach --pipe=cb_test --http=off

printf '%s\n' \
 '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}' \
 '{"jsonrpc":"2.0","id":2,"method":"tools/list"}' \
 '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"cb_status","arguments":{}}}' \
 | CopilotBuddy.exe mcp --pipe=cb_test

CopilotBuddy.exe shutdown --pipe=cb_test
```

## 9. 与 CLI / HTTP 的对应关系

MCP 工具与 CLI 子命令、HTTP 路由共用同一个命令控制器（`BotController`），参数名一致：

| MCP 工具 | CLI | HTTP |
|---|---|---|
| `cb_status` | `status` | `GET /status` |
| `cb_bots` | `bots` | `GET /bots` |
| `cb_select_bot` | `select-bot <name>` | `POST /select-bot` |
| `cb_start` | `start --bot= --profile=` | `POST /start` |
| `cb_stop` | `stop` | `POST /stop` |
| `cb_pause` / `cb_resume` | `pause` / `resume` | `POST /pause` / `POST /resume` |
| `cb_load_profile` | `load-profile <path>` | `POST /load-profile` |
| `cb_move_to` | `move <x> <y> <z>` | `POST /move` |
| `cb_move_stop` | `stopmove` | `POST /stopmove` |
| `cb_lua` | `lua <script>` | `POST /lua` |
| `cb_logs` | `logs --count=` | `GET /logs?count=` |
| `cb_shutdown` | `shutdown` | `POST /shutdown` |

新增工具时四处同步修改：`Host/McpTools.cs`、`Host/BotController.cs`、
`Host/CliCommands.cs`、`Host/HttpApiServer.cs`。
