# 消息盒子

ASP.NET Core 消息站与 MewUI Windows 桌面客户端，使用 .NET 10 和 SQLite。

## 开发

安装 .NET 10 SDK、[Task](https://taskfile.dev/) 和 CSharpier。
在仓库根目录执行：

```powershell
task server
task desktop
task verify
```

`task` 可列出所有命令，`task server:watch` 启用服务端热重载。
也可以直接在 IDE 中启动消息站的 `http` 配置，无须手动设置环境变量。

开发管理页：<http://localhost:5278/admin>

| 配置 | 仅限本地开发的默认值 |
| --- | --- |
| 管理员令牌 | `messagebox-dev-admin` |
| 发布 API 令牌 | `messagebox-dev-publisher` |
| 数据库 | 消息站项目下的 `artifacts\messagebox-dev.db` |

上述值是公开的开发占位值，不是部署凭据，只在 `Development` 环境加载。
生产环境必须自行设置 `MessageBox:AdminToken` 与 `MessageBox:ApiToken`。
`MESSAGEBOX_ADMIN_TOKEN`、`MESSAGEBOX_API_TOKEN`、`MESSAGEBOX_DB_PATH`
可覆盖对应配置；相对数据库路径以消息站内容根目录为基准。
不要将使用开发默认令牌的消息站暴露到公网。

## 发布消息

```powershell
$body = @{
    channelId = 'general'
    contentType = 'markdown'
    content = '# 构建完成'
    tags = @()
} | ConvertTo-Json
Invoke-RestMethod http://localhost:5278/v1/messages -Method Post `
    -Headers @{ Authorization = 'Bearer messagebox-dev-publisher' } `
    -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
```

在管理页创建订阅凭据后再连接客户端。发布凭据不能用于订阅。
