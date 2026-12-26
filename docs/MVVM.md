# 光屿相册 1.11.4 源码结构

隐私空间由 `PrivateGalleryViewModel` 管理扫描与取消，复用 `GalleryViewModel` 的筛选和 `FolderIndex` 的目录逻辑。每次解锁都会创建独立的 `PrivateDrive` 会话，关闭时取消在途请求。照片墙、撤销记录和二次验证信息不写入普通图库缓存。使用 `dotnet run --project Verification -c Release -- --private` 运行合成数据测试。

WinForms 和 AntdUI 负责显示与交互。主界面通过 INotifyPropertyChanged 观察图库结果，扫描和索引通过事件通知增量变化。ViewModels 和 Services 不持有窗口、控件或对话框。

| 目录 | 职责 |
| --- | --- |
| PhotoVault/Models | Photo 表示照片或视频，其他记录表示网盘文件、扫描范围和识别特征 |
| PhotoVault/ViewModels | GalleryViewModel 管理图库、筛选、排序和搜索结果。DriveSyncViewModel 合并目录差异并管理索引失效。IndexViewModel 调度自动识别和暂停。VideoViewModel 管理播放生命周期与另存，DownloadViewModel 管理原件下载和进度 |
| PhotoVault/Views/Main | MainWindow 及其分部类，负责控件、用户操作、绑定、会话和任务生命周期 |
| PhotoVault/Views/Controls | 照片墙、滚轮缩放、预览图和通用 UI |
| PhotoVault/Views/Dialogs | 网盘登录、GitHub 连接、目录选择、照片和视频预览 |
| PhotoVault/Services/Cloud | GitHub、百度和夸克的目录枚举及文件读取 |
| PhotoVault/Services/Media | 图片解码、EXIF 处理、Windows 视频封面提取、RangeVideoStream 分段读取和 LibVLC 输入适配 |
| PhotoVault/Services/Storage | 登录会话、内存缓存、SQLite 加密照片墙和智能索引、OriginalFiles 原件写入 |
| PhotoVault/Services/Search | OCR 和向量推理、搜索排序、手动识别 |
| PhotoVault/Assets/ChineseCLIP | 模型和词表，构建时映射至发布目录 Models |
| Verification | WinForms、模拟网盘、SQLite、真实模型和无声视频测试 |

## 数据流程

- Sidebar 管理主导航宽度和图标提示。Wall.Captions 负责卡片文件名与悬停提示。GitHubPreviews 先从本地加密缓存加载缩略图，未命中再取远端数据。
- GitHub 与网盘视频通过 RangeVideoStream 和 PlaybackInput 把媒体数据交给 VLC。VideoSource 将在线播放与原件另存分开，切换和关闭时取消旧任务。

- DriveSyncViewModel 从后台通道分批接收已选目录中的媒体数据，GalleryViewModel 维护当前列表和筛选结果。只有完整扫描成功才比较删除项。
- DriveCache 在缩略图落盘后发出通知。IndexViewModel 读取就绪记录，复用已存在的特征，缺失时通过 Recognition 识别。提交时再检查文件版本，避免慢任务把删除项重新写回。
- 查询先按媒体类型过滤，再匹配名称和文字，最后追加语义结果。搜索、手动索引和自动索引共享推理信号量。
- 旧版照片墙表首次打开时自动添加 pending 列。清除智能索引会同时清空现有待办，用户仍可手动补识别。照片墙缓存与智能索引有独立的清除入口。

本地导入和全盘扫描在后台通过 `LocalMedia.Inspect` 读取图片头，记录长边像素。图库保留全部记录，`GalleryViewModel` 在逐批追加、普通筛选及智能搜索时应用本地尺寸与视频后缀条件。设置存放在 general.json 中，云端来源不受影响。

GalleryViewModel 从百度和夸克的独立目录生成合并视图，Photo.Origin 决定预览、搜索与下载使用的账号。DeletionViewModel 按来源分组，DriveDeletion 负责在线核对和删除。RecycleStore 按登录会话加密保存 移除记录和独立到期时间（默认 3 天），写入成功后清理对应缓存和索引。还原和到期处理共享互斥锁。同步删除提交前先标记待核实，避免程序异常退出后重复删除。

GitHubDeviceLogin 负责设备码和续期。GitHubDevicePrompt 负责复制短码并打开浏览器。GitHubSession 用 DPAPI 分开保存登录和公开仓库信息。Cloud.Public 管理公开仓库读取及限额提示。

FolderIndex 从已加载的文件路径建立目录索引，GalleryViewModel 在媒体类型、文件名和智能搜索中共享目录条件。FolderTree 负责目录节点按需展开。Cloud.Video 管理 GitHub 封面的读取和缓存，VideoFrame 使用 LibVLC 在后台提取画面。

回收站复用 Wall、Preview 和 VideoPreview。BinReader 只在需要时更新失效缩略图地址，同一目录共享查询任务。回收站的文件引用与正常图库隔离。手动彻底删除和到期删除都由 DeletionViewModel 调用同一个文件身份核对与结果确认流程。

## 界面控件

常用控件在 Views/Controls/Ui.cs 中统一设置字体、颜色、提示弹窗、菜单和文件表格。界面使用 AntdUI 的 Panel、Avatar、Label、Button、Input、Select、InputNumber、Checkbox、Tree、Table、Progress、Slider、Modal 和 ContextMenuStrip。目录树按可见节点查询媒体类型，删除列表启用虚拟模式，长路径可悬停查看。

照片墙保留自绘与按需解码。图片缩放、二维码显示、回收站动态提示、LibVLC 播放区域和系统文件选择继续使用 WinForms 或系统组件。验证程序中的主界面、目录、仓库、删除确认等截图使用模拟数据。

AppWindow 负责统一标题栏和窗口配色。Appearance 管理外观偏好与系统颜色。AboutDialog 调用 GitHubReleases 获取公开发布版本，使用独立匿名连接，不复用图库客户端。

## 后台任务与窗口生命周期

- `WorkBoard` 由窗口持有。界面线程登记、选择和释放任务，后台线程仅更新最新进度文本。标题栏每 180 毫秒读取一次，避免每个文件都排队刷新。
- `DiskScanViewModel` 在工作线程枚举磁盘，使用有界队列分批送到照片墙。大列表筛选使用快照，按查询序号丢弃过期结果，合并期间追加的文件。
- `MainWindow` 始终保留本地视图。`EnsureCloudAccess` 统一处理云端入口，启用云端锁后需通过验证才能恢复账号与缓存。`cloudLife` 单独取消云端任务，保留本地扫描、筛选和索引。
- `SessionHealth` 检查已登录的网盘，并在写入过期状态前确认仍为原来的会话。
- `VideoPlaylist` 按照片墙位置记录视频和当前序号。`VideoPreview.Playlist` 在切换时取消旧请求，等待渲染器释放并重新解析新视频的来源，复用播放器窗口和 LibVLC 引擎。

## 本地媒体可读性检测

本地扫描、打开文件夹和导入结束时，MainWindow.RequestChecks 异步安排检测。LocalChecks 使用一个低优先级工作线程，滚动触发新的缩略图请求时暂停启动下一项。窗口关闭或图库刷新会取消当前检测。检测进度使用标题栏的 WorkBoard，异常结果分批交给照片墙处理，保留滚动位置。检测状态只绑定本次导入的文件对象，不写入原文件。

LocalMediaProbe 复用已解码的本地图片，其他图片通过 Windows 图像解码器读取像素，必要时走照片墙的解码流程。视频用静音、无窗口的 LibVLC 实例尝试解码，读取到视频帧就结束。文件被占用、发生变化或检测未能确定时保持可见。设置项 HideUnreadable 控制是否隐藏，默认关闭。

可通过以下命令运行专用验证，使用临时样本检查首屏展示、文件占用、异常标记、视频筛选和恢复显示。

    dotnet run --project Verification -c Release -- --probe
