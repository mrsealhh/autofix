# SCM Provider 配置（GitLab / GitHub / Gitee）

Autofix 通过 `IScmProvider` 统一创建评审、评论、读取检查、合并。当前实现：

| Provider | 创建评审 | 评论 | 合并 | 检查状态 | Webhook |
|---|---|---|---|---|---|
| GitLab | ✅ MR | ✅ | ✅ | ✅ Pipeline | ✅ |
| GitHub | ✅ PR | ✅ | ✅ | ✅ Check Runs | ✅（HMAC，待实例验证） |
| Gitee | ✅ PR | ✅ | ✅ | 有限（返回空） | ✅（Token，待实例验证） |

## 配置

```yaml
scm:
  default: gitlab            # gitlab | github | gitee
  providers:
    gitlab:
      baseUrl: https://gitlab.company.com
      api: v4
      mode: project-tokens
      tokens:
        ho/backend: secret:gitlab-ho-backend
      webhookSecretRef: secret:gitlab-hook-secret

    github:
      baseUrl: https://github.com        # 企业版填 https://github.company.com
      tokenRef: secret:github-bot

    gitee:
      baseUrl: https://gitee.com
      tokenRef: secret:gitee-bot
```

仓库配置里指定评审项目路径：

```yaml
repos:
  - id: ho-backend
    scmProject: ho/backend        # GitLab: group/project；GitHub/Gitee: owner/repo
```

## 令牌权限

### GitLab
- 角色 Maintainer
- scope `api`
- 受保护分支允许 Maintainer 合并
- 详见 `docs/gitlab-bot-setup.md`

### GitHub
- Classic PAT：`repo`（私有仓库）+ `read:org`（如需）
- 或 GitHub App：Contents/ Pull requests/ Checks 读写
- 机器人账号需要对目标仓库有 push 权限（合并到受保护分支需在 ruleset 允许列表）

### Gitee
- 私人令牌：`projects`（仓库读写）、`pull_requests`（PR）
- 机器人账号需为仓库成员，且有合并权限

## 环境变量

Token 通过 `SecretRef` 读取：

```powershell
$env:AUTOFIX_SECRET_GITHUB_BOT = "ghp_xxx"
$env:AUTOFIX_SECRET_GITEE_BOT  = "xxx"
$env:AUTOFIX_SECRET_GITLAB_HO_BACKEND = "glpat-xxx"
```

或使用 `AUTOFIX_SECRETS` JSON 字典。

## 说明

- `scm.default` 决定平台提交后使用哪个 Provider 创建评审/合并。
- 多仓项目可以混用 Provider：每个仓库通过 `scmProject` + Provider token map 选择。
- Webhook 地址：`/api/hooks/gitlab`、`/api/hooks/github`、`/api/hooks/gitee`。
- GitHub 使用 `X-Hub-Signature-256` HMAC；Gitee 使用 `X-Gitee-Token`。
- Gitee 的检查状态 API 能力有限，合并策略会按“无检查”处理，建议保留人工审批。
