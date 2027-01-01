# JustSchwab

- 项目目标框架是 .NET 11（`net11.0`）。系统自带的 `dotnet` 版本低于 11 时，用 `~/.dotnet/dotnet`。
- 运行测试：`dotnet test tests/JustSchwab.Tests`

## 开发准则

### 分层

- `Services/` 负责计算和业务流程，返回数据对象，不引用 Avalonia 控件。`Views/` 只负责显示和响应点击。
- 同一个业务公式只保留一份，例如账户估值用 `Valuation.CalculateAccountValue`。

### 数据模型

- 共享数据模型放在 `Models/`，按业务功能聚合。相关的小型 record 尽量放在同一文件中。仅供某个类内部使用的辅助类型保留为私有嵌套类型。
- 有明确主类型的文件按主类型命名，例如 `Trade.cs`、`AppSettings.cs`。多个并列模型共用文件时，使用业务名称加 `Models` 后缀，例如 `QuoteModels.cs`。包含较多独立业务逻辑的类型可以单独拆分。
- 核心业务模型直接使用业务名词，例如 `Trade`、`Position`。其他类型按职责命名，配置用 `Settings`，输入用 `Input`，操作结果用 `Result`，报表行用 `Row`，汇总用 `Summary`。名称应能独立表达业务含义，例如 `MonthlyReportRow`。
- `Dto` 用于明确的外部数据传输模型。避免使用含义模糊的 `DO`、`BO`、`VO` 后缀。

### C# 命名

#### 微软官方建议

优先遵循微软的 [.NET 命名指南](https://learn.microsoft.com/zh-cn/dotnet/standard/design-guidelines/naming-guidelines)、[类型成员命名指南](https://learn.microsoft.com/zh-cn/dotnet/standard/design-guidelines/names-of-type-members)和 [C# 标识符命名约定](https://learn.microsoft.com/zh-cn/dotnet/csharp/fundamentals/coding-style/identifier-names)。

- 类型、属性、方法和常量使用 `PascalCase`，参数和局部变量使用 `camelCase`，私有实例字段使用 `_camelCase`。接口名以 `I` 开头。
- 类和 record 用名词或名词短语，例如 `Trade`、`ClosingPrice`。属性用名词、名词短语或形容词描述数据或状态，例如 `Quantity`、`EntryMethod`。布尔属性使用肯定形式，例如 `HasFee`。
- 方法用动词或动词短语，说明调用时执行的操作。例如用 `NormalizeSymbol()` 表示标准化证券代码，用 `FindNewTrades()` 表示查找新增交易。避免用 `Code()`、`NewRows()` 这类只描述结果的名称。
- 遵循[基于任务的异步模式（TAP）](https://learn.microsoft.com/zh-cn/dotnet/standard/asynchronous-programming-patterns/task-based-asynchronous-pattern-tap)，异步方法名以 `Async` 结尾，例如 `FetchQuotesAsync()`。

#### JustSchwab 项目约定

- 判断方法优先用 `Is`、`Has`、`Can` 等开头，例如 `IsDividend()`。
- 同一业务概念在项目内使用统一术语，避免含义不清的缩写。金额可能混用美元和美分时，名称要写明单位，例如 `FeeInCents`。转换方法要写清方向，例如 `ConvertDollarsToCents()`。

#### 自动检查

- 主项目和测试项目在构建时使用 .NET SDK 内置的 IDE1006 分析器，规则写在 `.editorconfig`。用 `dotnet build -warnaserror:IDE1006` 可将命名警告视为错误。
- 分析器检查大小写、接口和私有字段前缀，以及带 `async` 修饰符的方法后缀。record 的位置参数会生成属性，按属性使用 `PascalCase`。
- 代码审查时确认方法名能表达动作、金额单位清晰，并检查直接返回任务且省略 `async` 的异步方法是否带有 `Async` 后缀。

### 可读性

- 单步的 `Where`、`Sum` 可以直接用。多步串联、带临时元组的 LINQ 改成 `foreach`，并给中间数据起名字。
- 一行里不要同时做请求、取值和排序，拆成有名字的步骤。
- 含义不明显的数字提成常量，并说明为什么取这个值。

### 注释

- 类型和方法用 `/// <summary>` XML 文档注释，需要时加 `<param>`、`<returns>`。
- 方法体内用 `//`，写业务原因和计算口径，不逐行翻译代码。

### 日志

- 写操作、外部请求的结果和失败原因都要记日志。
- 涉及数据库事务的，提交成功后再写日志。
- 日志不记金额、价格和 API key。

## Git 提交说明

- 使用中文撰写提交说明，保留 `feat:`、`fix:`、`refactor:`、`docs:` 等类型前缀。标题用一句话概括具体改动，避免“更新代码”“优化逻辑”等笼统描述。
- 标题后空一行，正文写清为什么改、主要改了什么，以及对用户或维护者有什么影响。多项改动分段或分点说明，避免只罗列文件名。
- 涉及配置、数据迁移或兼容性时，说明旧版本行为、升级后的处理方式，以及失败时如何保护或恢复数据。
- 记录实际执行的验证及结果。未运行相关测试或仍有已知限制时如实说明。纯文档或格式调整可简短交代目的和检查结果。
