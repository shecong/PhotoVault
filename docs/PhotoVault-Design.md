# 光屿相册 · Windows 客户端设计方案

## 1. 产品范围

第一版面向个人用户，在 Windows 电脑上把相机照片导入私有 GitHub 仓库，换一台电脑登录后可以直接浏览、整理和下载。每个图库绑定一个仓库、分支和根目录。首版只允许写入专用私有图库，已有任意目录结构的图片仓库先以只读方式打开。

先支持 SD 卡、盘符、拖放和相机厂商软件的输出文件夹。相机通过 USB 只显示为便携设备时，后续接入 Windows Portable Devices。相机实时取景、控制快门需要按机型对接厂商 SDK，独立于拍摄后自动导入。

## 2. 用户看到的界面

~~~text
┌ 光屿相册       [ 搜索文件名、标签、相机型号 ]       导入   同步   头像 ┐
│ 图库       │ 全部照片     年 / 月 / 日 / 全部     筛选    － ━━● ＋ │
│ 全部照片   │ 2026 年 12 月  ·  杭州                              │
│ 最近导入   │ ┌─────┐ ┌─────┐ ┌─────┐ ┌─────┐ ┌─────┐             │
│ 收藏       │ │     │ │   ♥ │ │     │ │     │ │  ↑  │             │
│ 最近删除   │ └─────┘ └─────┘ └─────┘ └─────┘ └─────┘             │
│ 我的相簿   │ 2026 年 11 月                                      │
│   海边旅行 │                                                     │
│   人像精选 │                                                     │
│ 同步中心   │ 已选 3 张    加入相簿   修改标签   下载原图   移至回收站 │
└ 设置       ┴ 私有图库 · 已同步 126 张 · 待上传 3 张 · 失败 1 张      ┘
~~~

- 照片墙占主窗口，按拍摄时间倒序。年视图显示月份封面，逐级点入，改变网格大小时保留当前照片的屏幕位置。网格居中裁切，大图完整显示。
- 单击选中，Ctrl / Shift 多选，双击或空格打开大图，方向键切换，滚轮缩放，Esc 返回。右侧信息栏显示镜头、快门、光圈、ISO、原文件名、同步状态。
- 导入页先显示本地预览、重复项、预计容量和目标图库。用户可批量指定相簿、风格和题材，确认后后台上传。自动导入仅对用户开启的来源生效。
- 风格可多选，如胶片、黑白、清新。题材可多选，如人像、风光、街拍。文件格式、机型和日期自动读取。相簿是逻辑集合，同一张照片可加入多个相簿。首版手动打标，后续增加本地识别建议。
- 例如选择“胶片 + 人像 + 2026 年”，三个条件取交集。同一维度内勾选多个值取并集。保存筛选条件即可生成智能相簿。
- 首次登录、空图库、离线、授权失效和同步失败分别提供操作入口。失败项可以单独重试。状态区区分“仅本机”“待上传”“已上传”“已校验”。

## 3. 技术选型

| 模块 | 实现 |
|---|---|
| 桌面程序 | C#、.NET 10 LTS、WinForms、AntdUI，首发 Windows x64 |
| 界面 | AntdUI 的 Menu、Input、Button、Tag、Drawer、Modal 和 Progress，照片墙采用自绘虚拟化控件 |
| 图片 | MetadataExtractor 读取 EXIF，SkiaSharp 解码、方向校正和缩放，首版 JPEG / PNG，其他格式显示支持状态 |
| 本地数据 | Microsoft.Data.Sqlite，按账号和图库隔离，数据库可从云端重建，未提交修改另存持久队列 |
| GitHub | HttpClient 调 REST API，System.Text.Json 序列化，Windows DPAPI CurrentUser 保护令牌 |
| 后台任务 | Channels 调度，SQLite 持久化任务，CancellationToken 取消过期加载请求 |

建议解决方案结构

~~~text
PhotoVault.sln
  src/PhotoVault.Desktop         窗口、照片墙、预览器、界面状态
  src/PhotoVault.Core            照片、分类、导入、同步与冲突规则
  src/PhotoVault.Infrastructure  GitHub、SQLite、缓存、EXIF、凭据
  tests/PhotoVault.Tests         去重、同步、异常恢复和图库兼容测试
~~~

用 IPhotoStore 读写原图，用 ILibraryRepository 管理索引和版本，用 IImportSource 封装文件夹与相机。首版两个存储接口共享 GitHub 实现。后续更换原图位置时，照片 ID、相簿和标签无需变化。

## 4. 登录和首次连接

> 以下为最初的 GitHub App 设计。v1.10.9 实际使用 OAuth App 设备授权，自动复制设备码，并申请 repo 权限。若要限制到指定仓库，可选用细粒度令牌。公开图库免登录只读。见[当前授权说明](./功能与开发参考.md#使用-github)。

1. 开发者注册 GitHub App，启用 Device Flow，只申请 Metadata 读取和 Contents 读写。用户安装时仅选择目标私有仓库。建议新建仓库时勾选 README，确保已有默认分支。
2. 客户端显示一次性设备码并打开 GitHub 官方验证页。按返回的间隔轮询，处理拒绝、超时和降速。客户端只配置 Client ID。
3. 登录后列出用户和 App 都能访问的仓库，选择分支和目录。检查私有状态、写权限、分支规则、图库格式版本。无写权限可浏览。空仓库提示先初始化。
4. 令牌到期前刷新，保存轮换后的令牌，授权失效时保留待同步任务。切换账号隔离缓存，退出时可清除本地预览，保留未上传文件并提示用户。
5. 私有仓库中的原图及 EXIF 仍可被有权限的人读取。导入前提示 GPS 风险。可选清除位置后上传副本，明确标记为处理后的副本。日志排除凭据、临时下载链接和位置数据。

## 5. 云端布局与在线预览

~~~text
photovault/
  library.json                       图库 ID、结构版本、默认存储方式
  originals/2026/12/ab/<id>.jpg      原始文件，id 为原文件 SHA-256
  thumbs/ab/<id>.jpg                 384 px 缩略图
  index/2026/12/ab.json              按拍摄年月和 ID 前两位分片
  albums/<albumId>.json              相簿名称、封面和排序
~~~

索引记录包含 id、originalName、storageKey、thumbKey、bytes、capturedAt、时区、相机、镜头、风格、题材、albumIds、favorite、编辑参数、deletedAt 和 revision。缺少拍摄时间时记录回退来源。目录分片在导入时确定，修改显示时间不会搬动原图。未知时区保留相机本地时间。原图去重依据文件字节，Git blob SHA 仅用于远端版本判断。

**受管图库**先读取分支提交和索引树，下载有变化的分片并写入本地数据库。优先加载可见缩略图并预取相邻一屏，打开大图时先展示缓存再拉取原图。缩略图磁盘缓存设上限，内存位图按最近使用顺序释放，滚动时取消无关任务。通过授权 API 按提交版本读取，避免保存会过期的下载地址。

**普通图片仓库**通过 Git Trees 递归枚举路径，遇到 truncated 按子树继续。先按路径和文件名展示占位符，按可见顺序下载图片生成本地缩略图。没有预生成缩略图时，首次预览可能需要下载整张原图。识别 LFS 指针并提示暂不支持。用户明确选择迁入后再复制到受管图库，保留源目录。

## 6. 同步与恢复

- 导入时监听文件落盘并定期补扫，等待大小稳定和可读取后复制到本地暂存区，校验哈希，生成缩略图并落库。拔卡前确认暂存完成。重复文件提示合并相簿，永不自动删除卡内照片。
- 每批先取远端 HEAD，以它作为父提交。用 Git Data API 创建原图、缩略图和索引 blob，基于原树创建新树，再创建提交，最后以 force=false 更新分支。只有分支更新成功才标记已上传。断网后重查远端状态再重试，避免重复提交。
- 同一图库单写入队列，小批量提交，遵循 Retry-After 和配额重置时间。前台每 60 秒检查一次远端版本，支持手动同步。网络恢复后先拉取再推送。GitHub 限流时延长间隔。本地拍完即显，跨设备为近实时。
- 编辑只更新索引。旋转和裁切保存参数，支持恢复原片，导出时再渲染。两台设备同时修改时，对比基线、本机和远端，合并不同字段；同字段冲突或一端删除一端编辑时保留双方，交用户选择。分支更新被拒时重新读取并合并。
- 删除先写 deletedAt，可从最近删除恢复。移除当前版本的文件仍可能保留 Git 历史，界面不能承诺彻底擦除。发现远端目录异常消失时暂停写入，不连带清空本地。
- 提供整库恢复，按原文件名导出，重名追加短 ID，逐张校验 SHA-256，生成失败清单和分类 JSON。上传完成与下载校验通过分别显示。原片另保留独立副本。

## 7. 容量与升级

GitHub 官方建议仓库理想小于 1 GB，强烈建议小于 5 GB，普通 Git 文件约 100 MiB 为硬限制。按每张 8 MB，1000 张原图已约 8 GB，另有缩略图和历史开销。建议产品在预计接近 1 GB 时提醒，首版单文件上限保守设为 50 MiB。以上产品阈值可配置。GitHub 对频繁写入和 API 调用有限流，不能承诺无限备份。

个人精选集可以使用纯 GitHub。长期存放相机原图建议选私有 S3 兼容对象存储，GitHub 保留分类索引和相簿，缩略图也可随原图迁移。对象存储需要独立授权和费用。迁移先复制、回读校验，再提交新 storageKey，旧副本由用户自行决定是否清理。已进入 Git 历史的文件不会因迁移自动释放空间。

## 8. 交付顺序与验收

| 阶段 | 交付内容 | 验收方法 |
|---|---|---|
| P0 闭环 | 登录、连接、导入、上传、照片墙、大图、原图下载 | 导入 30 张含重复项及竖拍照片，用全新本地缓存重新登录，核对去重、方向、原图哈希 |
| P1 整理 | 时间轴、筛选、相簿、收藏、回收站、非破坏编辑 | 一张照片加入两个相簿，修改分类后另一台电脑可见，恢复删除后原图一致 |
| P2 可靠性 | 文件夹监控、持久队列、限流、冲突、整库恢复 | 模拟断网、重启、令牌失效和双端编辑，确保无静默覆盖，恢复清单可核查 |
| P3 扩展 | WPD、RAW 内嵌预览、HEIC、对象存储 | 按实际相机样片测试，迁移前后逐文件核验 |

当前工作区为空，检测到 .NET 11 SDK。创建项目时以 net10.0-windows 为目标，先核对 .NET 10 目标包和桌面运行时，发布可用自包含 x64 包。本文为设计方案，尚未执行上述验收。

## 官方参考

- [AntdUI](https://github.com/AntdUI/AntdUI)
- [GitHub App 设备授权](https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/generating-a-user-access-token-for-a-github-app) · [刷新令牌](https://docs.github.com/en/apps/creating-github-apps/authenticating-with-a-github-app/refreshing-user-access-tokens)
- [Git Trees](https://docs.github.com/en/rest/git/trees) · [仓库内容 API](https://docs.github.com/en/rest/repos/contents) · [API 限流](https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api)
- [大文件与备份建议](https://docs.github.com/en/repositories/working-with-files/managing-large-files/about-large-files-on-github) · [仓库限制](https://docs.github.com/en/repositories/creating-and-managing-repositories/repository-limits) · [服务使用政策](https://docs.github.com/en/site-policy/acceptable-use-policies/github-acceptable-use-policies)
