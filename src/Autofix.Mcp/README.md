# Autofix MCP Server

`autofix-mcp` 是一个 **stdio MCP 服务端**，把 Autofix 控制平面开放给 Claude Desktop、Cursor、OpenCode 等支持 MCP 的客户端。

## 配置

```json
{
  "mcpServers": {
    "autofix": {
      "command": "dotnet",
      "args": [
        "run",
        "--project",
        "F:\\gitlab\\autofix\\autofix\\src\\Autofix.Mcp",
        "--no-build"
      ],
      "env": {
        "AUTOFIX_SERVER": "http://localhost:5080",
        "AUTOFIX_API_TOKEN": ""
      }
    }
  }
}
```

发布后可把 `command` 换成 `autofix-mcp.exe`。

## 工具

| 工具 | 说明 |
|---|---|
| `task_list` | 任务列表（可按 status/project 过滤） |
| `task_get` | 任务详情（repos/runs/events/verifications） |
| `task_create` | 创建需求，自动路由并生成 Task |
| `offer_list` | 待接单 Offer |
| `offer_accept` | 接单并创建 Run |
| `task_answer` | 回答 NeedsInput 任务 |
| `publish_list` | 发布单列表 |
| `runner_list` | Runner 列表 |
| `merge_policy` | 合并策略评分与阻断项 |

## 说明

- 只通过 HTTP API 访问控制平面，不直接读数据库。
- Token 走 `AUTOFIX_API_TOKEN`（服务端 `server.apiToken` 为空时可省略）。
- 日志全部写 stderr，stdout 只保留 JSON-RPC。
- 已验证：MCP 客户端可发现 9 个工具。
