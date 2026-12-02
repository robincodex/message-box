# 部署

消息站是一个 ASP.NET Core 应用，数据保存在单个 SQLite 文件中，内置管理网页。
以下以 Linux + systemd + Nginx 为例，其他平台同理。

## 发布

GitHub Release 提供 Windows 自包含单文件 `MessageBox.Server-<版本>-win-x64.zip`，
Docker 镜像发布在 `ghcr.io/robincodex/message-box-server`。也可以自行构建：

```bash
dotnet publish src/MessageBox.Server/MessageBox.Server.csproj -c Release -o /opt/messagebox
```

运行环境需要安装 ASP.NET Core 10 运行时；也可以加 `-r linux-x64 --self-contained` 发布独立程序。

### Docker

镜像支持 linux/amd64 与 linux/arm64，监听 8080 端口，数据库保存在卷 `/data`：

```bash
docker run -d --name messagebox -p 127.0.0.1:5000:8080 \
  -v messagebox-data:/data \
  -e MESSAGEBOX_ADMIN_TOKEN=… -e MESSAGEBOX_API_TOKEN=… \
  ghcr.io/robincodex/message-box-server:latest
```

在仓库根目录本地构建：`docker build -f src/MessageBox.Server/Dockerfile -t message-box-server .`

## 配置

生产环境不会加载 `appsettings.Development.json` 中的开发令牌，必须自行配置：

| 配置项 | 环境变量 | 说明 |
| --- | --- | --- |
| `MessageBox:AdminToken` | `MESSAGEBOX_ADMIN_TOKEN` | 管理网页令牌，必填 |
| `MessageBox:ApiToken` | `MESSAGEBOX_API_TOKEN` | 初始发送凭据，必填；首次启动写入数据库，之后可在管理页签发更多 |
| `MessageBox:DatabasePath` | `MESSAGEBOX_DB_PATH` | 数据库路径，默认程序目录下的 `messagebox.db`；相对路径以内容根目录为基准 |
| `MessageBox:ChannelTags` | — | 启动时导入尚不存在的频道及其标签，例如 `{"general": []}`；不会覆盖管理页中的修改 |

环境变量优先于配置文件。令牌应使用足够长的随机值，例如：

```bash
openssl rand -base64 32
```

示例 systemd 单元 `/etc/systemd/system/messagebox.service`：

```ini
[Unit]
Description=Message Box station
After=network.target

[Service]
WorkingDirectory=/opt/messagebox
ExecStart=/opt/messagebox/MessageBox.Server
User=messagebox
Environment=ASPNETCORE_URLS=http://127.0.0.1:5000
Environment=MESSAGEBOX_DB_PATH=/var/lib/messagebox/messagebox.db
EnvironmentFile=/etc/messagebox/secrets.env
Restart=on-failure

[Install]
WantedBy=multi-user.target
```

`/etc/messagebox/secrets.env` 只允许服务账户读取（`chmod 600`），内容为：

```ini
MESSAGEBOX_ADMIN_TOKEN=…
MESSAGEBOX_API_TOKEN=…
```

## HTTPS 与 WebSocket 反向代理

除本机调试外必须使用 HTTPS：订阅令牌、发送令牌和管理员令牌都通过请求头传输。
桌面客户端对 `https` 地址自动使用 `wss://` 连接实时推送。

代理必须同时转发普通 HTTP 请求和 `/v1/stream` 的 WebSocket 升级，并延长空闲超时：

```nginx
server {
    listen 443 ssl;
    server_name msg.example.com;
    # ssl_certificate / ssl_certificate_key …

    client_max_body_size 1m;

    location / {
        proxy_pass http://127.0.0.1:5000;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        proxy_read_timeout 1h;
    }
}

map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}
```

- 消息 API 支持部署在路径前缀下（如 `https://example.com/mbx/`），代理需把前缀下的
  HTTP 和 WebSocket 请求一起转发并去掉前缀；订阅链接中的地址要包含前缀。
- 管理网页目前只支持部署在站点根路径。
- 管理网页没有登录限流，建议在代理层限制 `/admin` 的来源 IP，或额外加一层认证。

## 初始化

1. 启动后访问 `https://msg.example.com/admin`，输入管理员令牌。
2. 在「设置」中修改消息站名称、logo（PNG 或 JPEG，最大 512 KiB，订阅的客户端会自动使用）
   和保留天数（默认 30 天，每小时清理一次过期消息）。
3. 创建频道和标签，并为频道分配允许的标签。
4. 签发凭据：
   - 「发送」凭据给业务系统调用 `POST /v1/messages`；
   - 「订阅」凭据会生成订阅链接，交给桌面客户端添加。
   签发结果只显示一次，丢失后只能撤销重新签发。

接口说明见 [protocol.md](protocol.md)。

## 备份

全部数据（频道、标签、凭据哈希、消息、幂等记录）都在数据库文件中。
SQLite 运行时会产生 `-wal` / `-shm` 文件，不要只复制主文件。推荐在线备份：

```bash
sqlite3 /var/lib/messagebox/messagebox.db ".backup '/backup/messagebox-$(date +%F).db'"
```

或停止服务后复制整个目录。恢复时停止服务，替换数据库文件（并删除旧的 `-wal` / `-shm`）后再启动。

> 数据库包含凭据哈希，但不包含明文令牌；备份文件仍应按敏感数据保存。

## 日志与凭据

- 消息站不在日志中记录令牌、订阅链接或消息正文；不要为排查问题而开启记录请求头的中间件或代理日志。
- Nginx 默认访问日志只记录路径和查询字符串，令牌在请求头或 URI 片段中，不会写入日志。
- 怀疑令牌泄露时，在管理页撤销对应凭据；被撤销的订阅连接会立即断开，客户端显示「已失效」。
- 更换管理员令牌只需修改配置后重启；更换初始发送令牌后，旧令牌会被新值覆盖。
