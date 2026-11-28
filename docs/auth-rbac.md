# 认证与项目成员

## 1. Token 模式（默认）

```yaml
server:
  apiToken: ""
  users:
    - name: zhangsan
      email: zhangsan@example.com
      role: Maintainer
      tokenRef: secret:user-zhangsan
    - name: wangwu
      email: wangwu@example.com
      role: Developer
      tokenRef: secret:user-wangwu
    - name: viewer
      email: viewer@example.com
      role: Viewer
      tokenRef: secret:user-viewer
```

- Token 通过 `AUTOFIX_SECRET_USER_ZHANGSAN` 等环境变量注入。
- 请求头：`X-Autofix-Token` 或 `Authorization: Bearer <token>`。
- 未配置 `users` 时：
  - 配置了 `apiToken` → 单一服务令牌；
  - 都没配置 → 本地匿名模式（等同 Admin，仅用于开发）。

角色门禁：

| 操作 | 最低角色 |
|---|---|
| 查看项目/任务/发布单 | Viewer |
| 创建需求、接单、回答、执行发布单 | Developer |
| 合并、发布审批、发布准备 | Maintainer |
| 全局配置/用户管理 | Admin |

## 2. OIDC / JWT 模式

```yaml
server:
  auth:
    mode: oidc
    authority: https://login.example.com/realms/company
    audience: autofix
    requireHttpsMetadata: true
    roleClaimType: roles
    nameClaimType: name
```

- Server 使用 `Microsoft.AspNetCore.Authentication.JwtBearer` 验证 Bearer Token。
- 客户端仍通过 `Authorization: Bearer <access_token>` 调用。
- `roleClaimType` 对应的 Claim 值需为 `Admin/Maintainer/Developer/Viewer` 之一。
- 未配置 `authority` 时自动退回 Token 模式。

## 3. 项目成员

`autofix.yaml` 的 `project.owners` 与 `project.members` 会在启动时同步到：

- `Users`
- `ProjectMembers`（ProjectId + UserId 唯一）

```yaml
project:
  owners: [zhangsan]
  members:
    - { user: wangwu, role: developer }
```

当前用于审计与后续项目级权限扩展；接口级权限目前按全局角色门禁执行。
