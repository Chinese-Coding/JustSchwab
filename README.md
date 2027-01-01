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

点击月份或全年合计打开明细，展开各项可逐笔查看出入金、平仓盈亏、股息及扣税等。未实现盈亏按证券列出本期变动、期末浮盈亏及其相对持仓成本的比例。已清仓证券的期初浮盈亏也计入本期变动。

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
2. 重新启动，在“导入交易”中选择 CSV。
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

### 本地设置

在“数据 → 打开账本文件夹”可找到 `config.toml`。Windows 默认位置为 `%LOCALAPPDATA%\JustSchwab\config.toml`。首次升级会导入 `appearance.txt`、`quotes.offline` 和 `backup.host`，将旧文件归档到 `state/legacy/`，把备份回执移到 `state/backup.receipt`。账本、恢复密钥、SSH 配置和 API 凭据独立保存。

建议在界面首次启用备份，以生成恢复密钥。需要手动调整超时时请先退出程序，编辑后重新打开。界面保存会重新生成 TOML，请勿在其中存放额外信息。读取失败时程序会提示并暂停自动备份，不覆盖原文件。以下为默认值。

```toml
[appearance]
theme = "system" # system、light 或 dark

[quotes]
offline = false # true 表示关闭启动时更新报价

[backup]
enabled = false
host = ""
interval_minutes = 5
on_startup = true
on_exit = true
on_change = true
change_delay_seconds = 5 # 连续变更合并等待，0–3600 秒
timeout_seconds = 120 # 上传超时，1–3600 秒
exit_timeout_seconds = 5 # 退出时等待，1–300 秒
```

### 自动备份到自己的服务器（可选）

如果手上已有备份，请先看 [如何识别和恢复 .jsbak 文件](docs/自动备份与恢复.md)。

在“数据 → 自动备份”配置后，桌面端通过系统 OpenSSH 的 SFTP 把加密快照单向上传到服务器。默认关闭。无需安装数据库或额外的服务端程序，也不需要服务器访问行情网站。

1. 在服务器上准备一个仅用于备份的普通用户，在该用户的 SFTP 登录目录中创建可写的 `justschwab` 子目录。限制其他用户读取这个目录。
2. 在电脑上安装 OpenSSH 客户端，配置密钥登录。可在 Windows 的 `%USERPROFILE%\.ssh\config` 或 Linux 的 `~/.ssh/config` 添加下面的配置，替换示例地址、用户名、端口和私钥路径。

   ```sshconfig
   Host schwab-backup
       HostName your-server.example.com
       User backup
       Port 22
       IdentityFile ~/.ssh/id_ed25519
       IdentitiesOnly yes
   ```

3. 首次运行 `sftp schwab-backup`，通过可信渠道核对服务器指纹后再接受。用 `cd justschwab` 检查目录，输入 `bye` 退出。再用 `sftp -oBatchMode=yes -oStrictHostKeyChecking=yes schwab-backup` 验证无需输入密码即可连接。私钥有口令时请先加载到 SSH 代理。
4. 在“数据 → 自动备份”填写 `schwab-backup`，点“测试连接”。测试会在远端 `justschwab` 目录创建、改名、删除一个空文件，不会发送账本。确认成功后勾选“启用自动备份”并保存。**立即将“打开账本文件夹”里的 `JustSchwab-backup.key` 单独备份到安全的离线位置**。这是程序随机生成的 AES-256-GCM 恢复密钥，以明文保存在本机，与 SSH 私钥不同。不要上传到备份服务器。丢失它将无法解密已有快照。
5. 再次打开自动备份窗口查看结果，或点“立即备份”强制上传。取消勾选“启用自动备份”并保存即可关闭，别名、密钥和历史版本都会保留。

首次启用或更换主机后约 5 秒检查。默认每 5 分钟检查，程序启动和账本刷新后约 5 秒也会检查，正常退出时再检查一次。启动、退出、账本变化三个开关相互独立。定时间隔可自定义为 1–10080 分钟，保存后生效。若只想在运行期间每半小时检查一次，请选择 30 分钟并关闭三个开关。程序关闭期间无定时任务。

快照通过 SQLite 备份接口生成，临时明文在本机处理。成功上传后记录本地回执，未变化时跳过。网络失败会在下次检查时重试。回执不检测远端文件是否被删除，更换同名主机或清理服务器后请点“立即备份”。

远端文件以 UTC 时间命名，上传完成后从 `.part` 改名为 `.jsbak`。每次上传都是完整的独立版本。程序不会删除远端历史版本或中断留下的临时文件，请定期检查磁盘空间，并按行情授权期限清理包含历史价格的备份。

**恢复**时先用 SFTP 下载完整的 `.jsbak` 文件。换电脑时先将对应的恢复密钥放入新电脑的账本目录，注意保留原有密钥。通过“数据 → 从备份恢复”选择下载的文件，校验成功后核对交易笔数并确认。恢复不需要启用自动备份。手动导出的 `.sqlite` 和危险操作前的本地备份仍是明文。

## 其他平台发布

```sh
dotnet publish src/JustSchwab -c Release -p:RuntimeIdentifier=linux-x64 -o artifacts/linux-x64
```

Linux 运行 `./artifacts/linux-x64/JustSchwab`。

## GitHub Actions 下载

推送到 `main` 的提交会自动测试并构建 Windows 与 Linux x64 安装包。可在 GitHub 仓库的 **Actions** 页面下载最近一次运行生成的 `JustSchwab-desktop-packages`，该构建产物保留 30 天。发布版本可推送形如 `v1.0.0` 的标签，Actions 会创建 GitHub Release，并附上 Windows ZIP 和 Linux AppImage。

Windows 图标已嵌入 EXE，同时用于应用窗口。未签名程序仍可能触发 SmartScreen“Windows 已保护你的电脑”提示。图标不会影响这项提示。要让 Windows 更可靠地确认发布者，需要使用代码签名证书给 EXE 签名，证书通常需要付费购买和续期；新证书签出的程序也可能需要积累信誉。没有签名时，用户只能通过确认来源可信后选择“更多信息”并继续运行。
