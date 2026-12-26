# JustSchwab

个人嘉信投资账本，使用 .NET 10、Avalonia 和 SQLite。支持从嘉信导入交易流水、记录交易、核对持仓和查看盈亏。界面截图来自 Windows 运行环境。

## 界面预览

### 当前持仓

查看持仓数量、均价、回本价、成本、报价、市值和浮动/已实现盈亏。顶部汇总净入金、流水现金、已实现交易盈亏、税后股息及其他、账户估值和累计总盈亏。持仓可按股票、基金、美国国债和期权筛选，也可以搜索代码、操作或备注。

![当前持仓界面](docs/images/持仓界面.png)

### 交易流水

流水支持按交易类型、分类、月份及代码、操作或备注筛选，并提供分页。可从嘉信 CSV 或 JSON 导入，也可手动记一笔；导入时会识别已有记录，并让用户确认待添加交易。

![交易流水界面](docs/images/交易流水界面.png)

### 清仓与到期

单独查看已清仓或已到期的证券/合约及其最后成交日期、已实现盈亏和税后分配。点击顶部的已实现盈亏卡片，可按证券展开逐笔平仓明细。盈亏按平仓净额减去分摊成本计算，空头开仓收入记为负成本。

![清仓与到期界面](docs/images/清仓与到期界面.png)

### 股息及其他收入

点击“税后股息及其他”卡片，可查看股息、股息扣税、资本利得分配等分类汇总，并展开到证券和逐笔记录。股息明细按税前金额列示，再投资买入不会重复计入收入。

![股息及其他明细](docs/images/股息界面.png)

### 已实现交易盈亏明细

明细弹窗按证券汇总平仓收益，展开后可查看每笔交易的日期、数量、净额和分摊成本。

![已实现交易盈亏明细](docs/images/已实现交易盈亏界面.png)

## Windows 使用

发布 Windows 单文件程序：

```sh
dotnet publish src/JustSchwab -c Release -p:RuntimeIdentifier=win-x64 -o artifacts/win-x64
```

然后双击 `artifacts/win-x64/JustSchwab.exe`。Windows 账本和报价保存在 `%LOCALAPPDATA%\JustSchwab`。首次使用可点击“导入交易”选择嘉信导出的 CSV 或 JSON 文件。

## 开发

用 Rider 打开根目录的 `JustSchwab.slnx`，或在项目根目录运行：

```sh
dotnet build
dotnet test
dotnet run --project src/JustSchwab
```

Linux 需要系统库 `libsqlite3.so.0`，桌面应用需要图形环境。

- `src/JustSchwab` 包含交易和持仓模型、SQLite 数据访问、核算与行情服务以及界面和筛选逻辑。
- `tests/JustSchwab.Tests` 包含账本、数据库、行情和界面测试。界面测试使用 Avalonia Headless 和内存数据库，无需图形桌面、个人流水或联网行情。只运行界面测试可用 `dotnet test --filter FullyQualifiedName~MainWindowTests`。
- `references` 存放原 Python 脚本和本地 Wealthfolio 参考源码，不参与编译。
- `artifacts` 存放发布版。本机的 `artifacts/previous` 还保留了原 Desktop 的 Git 元数据和 Rider 设置，清理产物时注意保留。

## 账本、行情与隐私

Linux 从本解决方案内运行时，开发版和发布版共用 `data/JustSchwab.sqlite`。独立 Linux 部署使用用户本地应用数据目录。移动或备份数据库前先退出应用。

行情可手动录入，也可导入包含 `Symbol` 和 `Price` 列的报价 CSV。自动报价会向 Yahoo Finance 发送持仓代码，报价可能延迟，美国国债需要手动录入或导入。可取消窗口底部的“启动时更新”关闭自动更新。

只分发对应平台的发布文件。不要分享账本数据库、交易导出或个人数据。

## 其他平台发布

```sh
dotnet publish src/JustSchwab -c Release -p:RuntimeIdentifier=linux-x64 -o artifacts/linux-x64
```

Linux 运行 `./artifacts/linux-x64/JustSchwab`。
