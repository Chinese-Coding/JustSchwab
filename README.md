# JustSchwab

个人嘉信投资账本，使用 .NET 10、Avalonia 和 SQLite。用 Rider 打开根目录的 `JustSchwab.slnx`，选择 `JustSchwab` 运行。

## 开发

在项目根目录执行以下命令。Linux 需要系统库 `libsqlite3.so.0`，桌面应用需要图形环境。

```sh
dotnet build
dotnet test
dotnet run --project src/JustSchwab
```

- `src/JustSchwab` 包含 Models（交易和持仓）、Data（SQLite）、Services（核算与行情）、Views（界面）和 ViewModels（筛选逻辑）。
- `tests/JustSchwab.Tests` 包含账本、数据库、行情和界面测试。运行 `dotnet test` 即可执行全部测试。界面测试使用 Avalonia Headless 和内存数据库，无需图形桌面、个人流水或联网行情。只跑界面测试可用 `dotnet test --filter FullyQualifiedName~MainWindowTests`。
- `references` 存放原 Python 脚本和本地 Wealthfolio 参考源码，不参与编译。
- `artifacts` 存放发布版。本机的 `artifacts/previous` 还保留了原 Desktop 的 Git 元数据和 Rider 设置，清理产物时注意保留。

## 账本和隐私

Linux 从本解决方案内运行时，开发版和发布版共用 `data/JustSchwab.sqlite`。首次启动没有账本且 data 中只有一个符合 `*_Transactions_*.csv` 的文件时会自动导入。Windows 使用 `%LOCALAPPDATA%\JustSchwab`，独立 Linux 部署使用用户本地应用数据目录。移动或备份数据库前先退出应用。

只分发对应平台的发布文件。不要分享 data 目录、交易导出或个人数据库。自动报价会向 Yahoo Finance 发送持仓代码，可在窗口底部关闭启动时更新。

## 发布

```sh
dotnet publish src/JustSchwab -c Release -p:RuntimeIdentifier=linux-x64 -o artifacts/linux-x64
dotnet publish src/JustSchwab -c Release -p:RuntimeIdentifier=win-x64 -o artifacts/win-x64
```

Linux 运行 `./artifacts/linux-x64/JustSchwab`。Windows 双击 `artifacts/win-x64/JustSchwab.exe`。
