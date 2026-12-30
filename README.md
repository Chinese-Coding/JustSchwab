# JustSchwab

个人嘉信投资账本，使用 .NET 11、Avalonia 和 SQLite。支持从嘉信导入交易流水、记录交易、核对持仓和查看盈亏。界面截图来自 Windows 运行环境。

## 界面预览

### 当前持仓

查看持仓数量、均价、回本价、成本、报价、市值、浮动/已实现盈亏和浮动收益率（浮动盈亏 ÷ 成本，可排序）。顶部汇总年化收益率（按出入金日期和账户估值计算的 XIRR）、净入金、流水现金、已实现交易盈亏、税后股息及其他、账户估值和累计总盈亏。持仓可按股票、基金、美国国债和期权筛选，也可以搜索代码、操作或备注。

![当前持仓界面](docs/images/持仓界面.png)

### 交易流水

流水支持按交易类型、分类、月份及代码、操作或备注筛选，并提供分页。可从嘉信 CSV 或 JSON 导入，也可手动记一笔；导入时会识别已有记录，并让用户确认待添加交易。流水和月度汇总显示手续费；流水默认把同一天同一证券的再投资股息和预扣税合成一行，税款显示在“手续费/税费”列，可用“合并股息与税”按钮关闭；重新导入嘉信文件可为已有记录补填手续费。

![交易流水界面](docs/images/交易流水界面.png)

### 月度汇总

按月和自然年列出收支、期末估值和收益率。收益率按资金加权计算，是这段时间的实际收益，不年化；本月和今年截至今天。

过去各月末的价格点“补齐历史价格”从 [Massive](https://massive.com) 查询（股票和期权，未按拆股调整），查不到的和美国国债点“月末估值”列手填。需要自己的 API key：设置环境变量 `MASSIVE_API_KEY`，或写进 `.env` 文件（放在数据目录或其上级目录；Linux 开发时即项目根目录）。免费套餐需要分别开通 Stocks Basic 和 Options Basic，只有最近 2 年的数据，每分钟 5 次请求。

按 Massive 的[市场数据条款](https://massive.com/legal/market-data-terms-of-service)，数据只供个人使用，授权结束后 30 天内要删除。备份文件也包含这些价格。

尚不支持拆股流水。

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

账本通过 EF Core 访问 SQLite。表结构和审计触发器由 `Data/Schema.sql` 管理，`Store` 通过 SQLite 的 `user_version` 检查账本格式。报价、分类和历史收盘价统一使用 SQLite 的 `INSERT ... ON CONFLICT DO UPDATE`，更新时保留首次写入时间。触发器分别审计报价、分类和手记历史价格的新增、修改和删除。同价刷新行情时间不会新增审计记录。Windows 单文件发布使用部分裁剪。EF Core 会产生 IL2026 和 IL2104 警告。升级 .NET 或 EF Core 后，请用发布版和临时账本验证导入、重开、去重、撤销、恢复、审计和交易回滚。

账本时间统一使用 UTC 文本，精确到毫秒。交易、报价、历史收盘价和分类的 `insert_time` 记录首次写入，`update_time` 记录应用最近一次写入。交易导入批次沿用首次写入时间。审计表只追加，只有 `insert_time`。行情时间单独存为 `quote_time`，交易日和估值日仍为 `day`。

- `src/JustSchwab` 包含交易和持仓模型、SQLite 数据访问、核算与行情服务以及界面和筛选逻辑。
- `tests/JustSchwab.Tests` 包含账本、数据库、行情和界面测试。界面测试使用 Avalonia Headless 和内存数据库，无需图形桌面、个人流水或联网行情。只运行界面测试可用 `dotnet test --filter FullyQualifiedName~MainWindowTests`。
- `references` 存放原 Python 脚本和本地 Wealthfolio 参考源码，不参与编译。
- `artifacts` 存放发布版。本机的 `artifacts/previous` 还保留了原 Desktop 的 Git 元数据和 Rider 设置，清理产物时注意保留。

## 账本、行情与隐私

Linux 从本解决方案内运行时，开发版和发布版共用 `data/JustSchwab.sqlite`。独立 Linux 部署使用用户本地应用数据目录。同一份账本只允许一个 JustSchwab 实例运行，启动时会独占旁边的 `JustSchwab.sqlite.lock` 文件。退出后锁自动释放，无需删除锁文件。运行期间请勿用其他程序修改账本。移动或备份数据库前先退出应用。

在 SQLite 中执行 `PRAGMA user_version;` 可查询账本格式版本。`Schema.sql` 只在空库中执行。当前格式为第 3 版，未设版本号的旧账本返回 0。应用不会覆盖旧版或更高版本的账本。

**本版不兼容旧账本和旧备份。** 重新导入前请确认已有完整的交易 CSV。CSV 不包含手动添加的交易、分类、报价、历史收盘价和操作记录。

1. 退出程序，保留旧账本副本，将原来的 `JustSchwab.sqlite` 移出数据目录。Windows 数据目录为 `%LOCALAPPDATA%\JustSchwab`。
2. 重新启动，在“导入交易”中选择 CSV。Linux 首次启动时，若数据目录下只有一个匹配 `*_Transactions_*.csv` 的文件，会自动导入。
3. 核对交易笔数、现金余额和持仓。确认无误后再决定是否删除旧账本副本。

窗口右上角的“数据”菜单提供：

- **打开账本文件夹** 和 **打开日志文件夹** 可直接打开数据目录和其中的 `logs` 子目录。遇到旧账本时，提示窗口也提供这两个按钮。
- **导出备份**：把账本存成一个 `.sqlite` 文件。备份包含全部账目和操作记录，不加密。
- **从备份恢复**：用备份替换当前的交易、报价、历史价格和分类，可用于换电脑。操作记录与备份中的记录合并。
- **撤销上次导入**：删除最近一次导入的交易，手动添加的保留。再次执行会撤销更早的一次导入。如果之后的交易依赖这批数据，撤销会被拒绝。
- **清空交易**：删除全部交易，保留分类、报价和历史价格。
- **操作记录**：查看最近 500 条变动。

恢复、撤销导入和清空之前会自动备份到数据库旁的 `backups/`，这些文件不会自动删除。

操作记录由数据库触发器写入，用其他工具直接修改交易、报价或分类也会记下。它不能防住有意篡改：能改数据库文件的人也能删掉触发器和记录。

诊断日志在数据库旁的 `logs/`，每天一个文件，保留 30 天；单个文件超过 5 MB 时另起新文件。日志使用 Serilog 写入。

行情可手动录入，也可导入包含 `Symbol` 和 `Price` 列的报价 CSV。自动报价会向 Yahoo Finance 发送持仓代码，报价可能延迟，美国国债需要手动录入或导入。可取消窗口底部的“启动时更新”关闭自动更新。

只分发对应平台的发布文件。不要分享账本数据库、交易导出或个人数据。

## 其他平台发布

```sh
dotnet publish src/JustSchwab -c Release -p:RuntimeIdentifier=linux-x64 -o artifacts/linux-x64
```

Linux 运行 `./artifacts/linux-x64/JustSchwab`。

## GitHub Actions 下载

推送到 `main` 的提交会自动测试并构建 Windows 与 Linux x64 安装包。可在 GitHub 仓库的 **Actions** 页面下载最近一次运行生成的 `JustSchwab-desktop-packages`，该构建产物保留 30 天。发布版本可推送形如 `v1.0.0` 的标签，Actions 会创建 GitHub Release，并附上 Windows ZIP 和 Linux AppImage。

Windows 图标已嵌入 EXE，同时用于应用窗口。未签名程序仍可能触发 SmartScreen“Windows 已保护你的电脑”提示。图标不会影响这项提示。要让 Windows 更可靠地确认发布者，需要使用代码签名证书给 EXE 签名，证书通常需要付费购买和续期；新证书签出的程序也可能需要积累信誉。没有签名时，用户只能通过确认来源可信后选择“更多信息”并继续运行。
