# 消息站协议

本文描述消息站对外的 HTTP / WebSocket 接口。所有 JSON 字段使用 camelCase，
时间为带时区的 ISO 8601（UTC）。消息正文格式见 [message-format.md](message-format.md)。
可执行的发布、更新和删除请求示例见 [messages.http](messages.http)；.NET 程序可直接使用
[客户端库](client-library.md)。

## 认证

| 凭据 | 传递方式 | 可用接口 |
| --- | --- | --- |
| 发送凭据 | `Authorization: Bearer <令牌>` | `POST /v1/messages`、`PUT /v1/messages/{id}`、`DELETE /v1/messages/{id}` |
| 订阅凭据 | `Authorization: Bearer <令牌>` | `GET /v1/subscription`、`GET /v1/messages*`、`/v1/stream` |
| 管理员令牌 | `X-Admin-Token: <令牌>` | `/admin/api/*`，包括消息查询与删除 |

- 发送凭据与订阅凭据在管理页签发，令牌只在签发时显示一次；消息站只保存哈希。
- 配置项 `MessageBox:ApiToken` 会作为初始发送凭据写入，便于首次接入。
- 两类凭据互不通用：发送凭据不能订阅，订阅凭据不能发送。
- 令牌无效、已撤销或用途不符时返回 `401`，不说明具体原因。

## 授权范围

每个凭据有频道范围和标签范围，均可选“全部（含未来新增）”或显式列表。

- 标签 `uncategorized` 是系统保留值，表示无标签消息；发送无标签消息必须单独授予此权限，
  “全部标签”已包含它。
- 订阅凭据只能收到授权频道中、标签与授权范围有交集的消息；无标签消息需要 `uncategorized`。
- 发送带标签消息时，每个标签都必须同时被凭据授权且已分配给目标频道。

## 发送消息

`POST /v1/messages`

```json
{ "channelId": "builds", "contentType": "markdown", "content": "# 构建完成", "tags": ["ci"] }
```

| 字段 | 说明 |
| --- | --- |
| `channelId` | 频道标识，匹配 `[a-z0-9_-]+` |
| `contentType` | `markdown` 或 `card` |
| `content` | 正文，UTF-8 最大 128 KiB |
| `tags` | 标签标识数组，不能重复；空数组表示未分类 |

可选请求头 `Idempotency-Key`（1–128 个字符）：

- 同一发送凭据下的同一个键在 **5 分钟** 内只会创建一条消息，重复请求返回首条消息，`isDuplicate` 为 `true`。
- 有效期内同一个键对应的请求内容（频道、格式、正文、标签）必须相同，否则返回 `409 idempotency_conflict`。
- 有效期过后，该键可以重新使用。

成功返回 `200`：

```json
{
  "message": {
    "id": "d82617275cd445c69a2134d957aef5ad",
    "sequence": 42,
    "revision": 1,
    "updatedAt": null,
    "deleted": false,
    "channelId": "builds",
    "contentType": "markdown",
    "content": "# 构建完成",
    "tags": ["ci"],
    "createdAt": "2025-01-01T08:00:00+00:00"
  },
  "isDuplicate": false
}
```

## 更新和删除消息

发送凭据只能更新或删除自己创建的消息；消息 ID 不变，频道和创建时间不变。
更新后消息仍保留原创建位置，并以新 `sequence` 进入同步流。更新请求可指定 `expectedRevision`，
仅当它等于当前修订号时才成功，否则返回 `409 revision_conflict` 和 `currentRevision`。
更新时仍会校验凭据对新格式、正文和标签的发布权限。

`PUT /v1/messages/{id}`：

```json
{
  "contentType": "markdown",
  "content": "# 已更新",
  "tags": ["ci"],
  "expectedRevision": 1
}
```

成功返回 `200` 和更新后的完整消息；修订号递增，`updatedAt` 为编辑时间。更新不产生新消息通知。

`DELETE /v1/messages/{id}` 成功返回 `204`。服务端保留消息 ID 和创建时间，并以新的 sequence
发送删除墓碑；客户端收到后删除本地消息及不再被其他消息引用的图片缓存。重复删除不会再次推进
同步游标，仍返回 `204`。
管理页可以分页查看和搜索消息，并通过相同的墓碑机制删除任意消息。

## 订阅信息

`GET /v1/subscription` 返回订阅可见的目录，客户端添加订阅前用于预览。

```json
{
  "stationId": "…",
  "id": "订阅凭据标识",
  "name": "消息站名称",
  "channels": [{ "id": "builds", "name": "构建", "tags": ["ci"] }],
  "tags": [{ "id": "ci", "name": "CI" }],
  "includesUncategorized": true,
  "logoSha1": "当前生效 logo 的 SHA1"
}
```

`stationId` 在消息站数据库内稳定，客户端用 `stationId + 消息 id` 对多个订阅收到的同一消息去重。

`GET /v1/station/logo` 无需认证，返回当前 logo（PNG 或 JPEG），`ETag` 为内容 SHA1，
支持 `If-None-Match` 返回 `304`。未上传时返回消息站内置的默认图标。桌面客户端在获取订阅信息时
比较 `logoSha1`，变化后才重新下载并缓存。

## 同步

消息的 `sequence` 在消息站内单调递增。同步使用**独占游标**：客户端保存上一批的
`nextCursor`，下次请求 `after = nextCursor`，只返回序列号大于它的消息。

| 接口 | 用途 |
| --- | --- |
| `GET /v1/messages/initial?limit=100` | 首次订阅：返回授权范围内最新的最多 100 条消息，`nextCursor` 定位到当前末尾，更早历史不再补齐 |
| `GET /v1/messages?after=<游标>&limit=100` | 补发：按序列升序返回游标之后的下一批 |

`limit` 范围 1–100，默认 100。返回：

```json
{ "messages": [ … ], "nextCursor": 42, "hasMore": false }
```

- `messages` 按 `sequence` 升序排列。
- 每条消息包含 `revision`、`updatedAt` 和 `deleted`。同一 ID 的较高修订号覆盖客户端当前内容；
  删除消息的 `deleted` 为 `true`，正文和标签为空，客户端应移除该消息。
- 更新标签可能导致曾经可见的订阅者不再匹配新标签。服务端会向仅匹配历史标签的订阅者发送空内容墓碑，
  避免泄露新标签范围之外的正文；仍匹配当前标签的订阅者收到更新后的正文。
- 客户端应在**成功保存本批消息之后**再持久化 `nextCursor`，保证中途失败可以重放。
- `hasMore` 为 `true` 时应立即继续请求下一批。
- 本批为空时，`nextCursor` 可能直接前进到消息站当前末尾（跳过了不可见的消息），应以它为准。

## 实时推送

`GET /v1/stream?after=<游标>`，升级为 WebSocket（HTTPS 下使用 `wss://`），认证方式同上。

- 服务端从游标之后开始，把可见消息按批次以文本帧发送，每帧是一个与同步接口相同的
  `MessageSyncBatch` JSON；之后持续推送新消息。
- 客户端处理完一帧后，用其中的 `nextCursor` 更新游标；断线重连时用最后保存的游标，
  不会丢失消息。
- 订阅凭据被撤销时，服务端以关闭码 `1008`（PolicyViolation）关闭连接；之后的请求返回 `401`，
  客户端收到 `401` 应停止重连。
- 握手失败：无效凭据返回 `401`；非 WebSocket 请求或游标缺失、为负数返回 `400`。

桌面客户端的做法：首次订阅调用 `initial`，之后先用 `messages?after=` 补发到
`hasMore = false`，再连接 `stream`；断线后等待 5 秒重试，重试前同样先补发。

## 错误

错误响应体为 `{ "error": "错误码", "message": "说明" }`。

| 状态码 | 错误码 | 说明 |
| --- | --- | --- |
| 400 | `invalid_identifier` | 频道或标签标识为空或不匹配 `[a-z0-9_-]+` |
| 400 | `unsupported_content_type` | `contentType` 不是 `markdown` 或 `card` |
| 400 | `invalid_content` | 正文为 null |
| 400 | `message_too_large` | 正文超过 128 KiB |
| 400 | `invalid_card` | 卡片 JSON 不合法，`message` 中包含出错位置 |
| 400 | `invalid_tags` / `invalid_tag_id` / `duplicate_tag` | 标签数组为 null、含 null 或重复 |
| 400 | `channel_not_authorized` | 凭据无权向该频道发送 |
| 400 | `tag_not_allowed_in_channel` | 标签未分配给该频道 |
| 400 | `tag_not_authorized` | 凭据无权使用该标签，或无权发送未分类消息 |
| 400 | `invalid_idempotency_key` | 幂等键长度不在 1–128 之间 |
| 400 | `invalid_cursor` / `invalid_batch_size` | 游标为负数或 `limit` 不在 1–100 之间 |
| 400 | `invalid_message_query` | 管理消息查询游标、页大小或关键字不合法 |
| 401 | — | 未认证、凭据无效或用途不符 |
| 404 | `channel_not_found` / `message_not_found` | 目标频道或消息不存在，或消息不属于当前发送凭据 |
| 409 | `idempotency_conflict` | 同一幂等键对应了不同的请求内容 |
| 409 | `revision_conflict` | 消息修订号已变化 |
| 413 | — | 请求体超过 1 MiB |

## 限制

| 项目 | 值 |
| --- | --- |
| 单条正文 | 128 KiB（UTF-8） |
| 请求体 | 1 MiB |
| 每批同步 | 最多 100 条 |
| 首次同步 | 最新 100 条 |
| 幂等键有效期 | 5 分钟 |
| 消息站保留期 | 默认 30 天，管理页可改；每小时清理一次 |

## 管理接口

`/admin/api` 下的接口供内置管理页使用，均需 `X-Admin-Token`：

| 方法与路径 | 说明 |
| --- | --- |
| `GET/PUT /admin/api/settings` | 消息站名称与保留天数；返回的 `logoSha1` 为 null 表示使用默认图标 |
| `PUT /admin/api/settings/logo` | 上传 logo，请求体为原始图片，只接受 PNG 或 JPEG，最大 512 KiB，否则返回 `400 invalid_logo_format` / `invalid_logo_size` |
| `DELETE /admin/api/settings/logo` | 恢复默认图标 |
| `GET /admin/api/channels`、`PUT /admin/api/channels/{id}` | 列出、新建或重命名频道 |
| `PUT /admin/api/channels/{id}/tags` | 设置频道允许的标签 |
| `GET /admin/api/tags`、`PUT /admin/api/tags/{id}` | 列出、新建或重命名标签 |
| `GET/POST /admin/api/credentials` | 列出或签发凭据（`kind` 为 `subscription` 或 `publisher`），签发结果含一次性令牌 |
| `PUT/DELETE /admin/api/credentials/{id}` | 修改授权范围或撤销凭据 |

订阅链接格式为 `https://消息站地址[/路径前缀]/subscribe#token=<订阅令牌>`。
令牌放在 URI 片段中，打开说明页时不会发送到服务端。
