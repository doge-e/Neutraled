# NLS Semantics（Task129–130 有界语义分析与统一诊断）

状态：**Proposed — Not Approved — Not Frozen**。本文描述的是 P2-R10 落地的有界语义分析模块与
分析诊断模型，是候选实现说明，**不是**对 GML / Lua / NTL / Dialogue 完整语义规范的批准，也**不是**
产品级统一诊断排序/严重级别协议的批准。依赖 Owner 决策的项（B-03 / B-10 / B-11 等）状态不变；
本实现不修改任何 PROJECT_MODEL 文件或决策状态。

- 源码：`builder/NlsSemanticAnalysis.cs`（1,459 行）、`builder/NlsAnalysisDiagnostics.cs`（403 行），
  `NetNamespace` 为 `Neutraled.Builder`，仅依赖 BCL 与既有 NLS 类型。
- 测试：`tools/nls-semantics-test.ps1`（455 行，130 checks）。
- 边界：只读消费 `NlsCore.cs` / `NlsIr.cs` 的公共 API；**未修改** `NlsIr.cs` 与
  `NlsIrSerializer.cs`。模块提供 public API 供后续流水线/编辑器调用，当前不接入
  `builder/Program.cs` 的 CLI 分发（与既有 NLS 切片一致，由测试与后续消费者调用）。

## 1. 入口与结果

| 类型/入口 | 行为 |
| --- | --- |
| `NlsSemanticAnalyzer.AnalyzeSource(NlsSourceText?, NlsAnalysisOptions?)` | 用 `NlsFrontendRegistry` 解析源文本后再做语义分析。 |
| `NlsSemanticAnalyzer.AnalyzeParseResult(NlsFrontendResult?, NlsSourceText?, NlsAnalysisOptions?)` | 分析已有 ParseResult；源文本可选（用于源位置越界检查）。 |
| `NlsSemanticAnalyzer.AnalyzeDocument(NlsIrDocument?, NlsSourceText?, NlsAnalysisOptions?)` | 分析统一 IR 文档（含 `Diagnostics` 与 `Units`）。 |
| `NlsAnalysisOptions` | `AnalyzeSymbols` / `AnalyzeSpans` / `AnalyzeStructure` 默认 `true`；`StrictGlobals` 默认 `false`；`MaxDepth` 默认 `NlsLimits.MaxDepth=200`。 |
| `NlsAnalysisResult` | `SourceFile`、`Language`、`Diagnostics`、`ErrorCount`/`WarningCount`/`InfoCount`、`Count`、`HasErrors`、`CanContinue`（无 Error 即为 `true`）、`HasCode`/`CountByCode`。 |

- `null` 入参（源、ParseResult、文档）一律产生 `nls-semantic-null-input`（Error）并返回，
  **不抛异常**。`CanContinue=false` 只表示结果含 Error，分析器本身不会异常中止。
- 前端失败（`Ok=false`、`Tree=null`）只把错误留作诊断并给出 `nls-semantic-parse-failed`；
  带部分树的失败（`Ok=false`、`Tree!=null`）给出 `nls-semantic-partial-tree`（Warning）后
  **继续**扫描现有节点，供编辑器在不完整文件上工作。
- ParseResult 自带的诊断被复制为 `Phase=Parse` 的诊断；语义分析自己的诊断 `Phase=Semantic`；
  `Phase=Conversion` 为后续阶段预留，本切片不产生。
- **无静态可变状态**：每次调用新建 registry、作用域链、内建集合与去重集合；一个 fixture
  失败不会污染下一次分析（测试覆盖「坏源→好源→坏源」的恢复性）。

## 2. 诊断模型

- 稳定 code：`nls-semantic-` 家族，kebab-case，共 31 个 `public const string` 常量
  （`NlsAnalysisCodes`），沿用既有 `nls-parse-*` / `nls-ir-*` 风格。code 是测试断言的一部分，
  不应随意改名。
- 严重级别复用 `NlsSeverity`（Error/Warning/Info）；位置使用 `NlsSpan` 与逻辑文件名
  （`SourceFile` 为空表示未提供源），消息为人类可读文本。
- **确定性去重**：同一 `(code, sourceFile, span)` 只输出一次，保留首次插入者；跨阶段也去重
  （例如 Parse 与 Semantic 对同一位置同一 code 只留一条）。
- **局部稳定排序**（仅本模块）：有 offset 的按 offset、行、列、结束行、结束列、code、severity、
  message、插入序；无 offset 但有行列的随后；`IsUnset` 的 span 最后。**该排序是模块内局部规则，
  不是全产品统一诊断排序协议**（B-11 未批准），消费者不应把它当作跨模块全序。
- 缺失源位置、未知节点种类、非法 span 均不会使诊断系统崩溃：`NlsAnalysisDiagnostic` 对
  `null` code/message/sourceFile 做空值归一；`Span` 保持值类型语义；`ToString` 可安全渲染
  未设置/畸形 span。

## 3. IR 结构与源位置检查

| 检查 | 诊断码 | 级别 |
| --- | --- | --- |
| 文档无 unit | `nls-semantic-empty-document` | Warning |
| 多个顶层 unit | `nls-semantic-root-count` | Error |
| 顶层 unit 种类不是 `Root`（仅在种类可判定时） | `nls-semantic-root-kind` | Error |
| `Root` 带父节点 | `nls-semantic-root-structure` | Error |
| IR kind 缺失/Unknown | `nls-semantic-unknown-kind` | Error |
| kind 文本无法识别（含 `syntaxKind` 属性非法） | `nls-semantic-unknown-syntax-kind` | Error |
| span 未设置 | `nls-semantic-unset-span` | Warning |
| span 倒置 / 结束列为 0 | `nls-semantic-malformed-span` | Error |
| offset/length 只缺其一 | `nls-semantic-span-offset` | Warning |
| span 越出源文本（行、列或 offset 范围） | `nls-semantic-span-out-of-source` | Error |
| 子节点 offset 范围不在父范围内 | `nls-semantic-child-span` | Warning |
| 深度超过 `MaxDepth` | `nls-semantic-depth-limit` | Error（停止下钻该分支） |

结构检查（均为 `Semantic` 阶段，缺名类为 Error，形状类为 Warning）：`Function` 缺名
`nls-semantic-missing-name`；函数应恰有 1 个 `Parameters` 与 1 个 `Block`
（`nls-semantic-function-structure`）；`Parameters`/`Parameter` 的归属与子节点形状
`nls-semantic-parameter-structure`；GML 重复参数 Error、Lua 重复参数 Warning
（`nls-semantic-duplicate-parameter`）；变量缺名/结构（`nls-semantic-variable-structure`）；
赋值形状（`nls-semantic-assignment-structure`）；`Block` 父节点（`nls-semantic-block-structure`）；
`If`/`ElseIf`/`Else`（`nls-semantic-branch-structure`）；`Return`/`Call`/`Binary`/`Unary`/
`Member`/`Index`/`ExpressionStatement`（`nls-semantic-expression-structure`）；叶子节点带子
（`nls-semantic-leaf-structure`）。

说明：本模块**不重复实现** `NlsIrValidator`，也不与既有 `nls-ir-*` 校验共用诊断；两者可以
并行使用。未知 IR kind 只报 `nls-semantic-unknown-*`，不会臆测其结构或顶层 root 类型，
因此不会叠加 `nls-semantic-root-kind`。

## 4. 有界符号语义

按 `SourceLanguage`（或 ParseResult.Language / document.Language）分派 `NlsSemanticProfile`：

| 语言 | 符号分析 | 同作用域重复声明 | 块级局部 | 未声明读取 |
| --- | --- | --- | --- | --- |
| GML | 是 | Error | 否（函数作用域） | 默认 Warning；`StrictGlobals=true` 时 Error |
| Lua | 是 | Warning（允许 shadowing） | 是（每个 block 新作用域） | Info（动态全局） |
| NTL | 否 | — | — | — |
| Dialogue | 否 | — | — | — |
| 未知枚举 | 否 | — | — | — |

- 声明来源：GML `var` / `function` / 参数；Lua `local` / `function` / 参数。
- 未声明读取：`nls-semantic-undeclared-reference`；内建名称白名单（GML 43 个、Lua 34 个）与
  已解析声明不会触发。
- 对未声明名字的**写入**只产生 `nls-semantic-implicit-global`（Info）并记入本次分析的隐式
  全局集合，后续同名读取不再报未声明；该集合是每次调用新建的，不跨调用保留。
- 重复声明：`nls-semantic-duplicate-declaration`，消息带已有声明位置；Lua 按 Warning 处理。
- **明确不做**：完整 GML/Lua 全局符号表、宏/枚举、实例变量与动态字段、表构造、闭包捕获、
  跨文件符号、类型检查、调用参数个数检查、跨语言语义。动态语言中无法证明的引用一律是
  unknown 或非致命诊断，**不假装拥有完整全局符号表**。

## 5. 边界与对其他工作流的接口假设

- `NlsIr.cs` / `NlsIrSerializer.cs` **未修改**。本模块只读 `NlsIrDocument.SourceFile/Language/
  Diagnostics/Units` 与 `NlsIrUnit.Kind/Span/SourceLanguage/Name/Value/Children/
  Attributes["syntaxKind"]`。若工作流 C 增加源文本快照等字段，本模块不依赖这些新字段，保持兼容；
  但若改变 IR kind / 结构语义，需重跑 `tools/nls-semantics-test.ps1`。
- IR 输入与 ParseResult 输入互不依赖；同时持有两者时建议以 ParseResult 为语义来源，IR 仅作为
  转换后校验对象（本模块两者都支持）。
- 源文本可省略：此时不做「span 越出源文本」的位置比对，`SourceFile` 来自参数或
  `document.SourceFile`。
- 前端契约依赖：`NlsFrontendResult.Ok/Tree/Diagnostics/Language`；partial tree 由
  `Ok=false` + `Tree!=null` 表达。
- 与 B-11 的关系：局部去重/局部排序只保证本模块输出确定性，不宣称完成全产品统一诊断
  排序/严重级别协议。

## 6. 测试与当前结果

`tools/nls-semantics-test.ps1` 用临时 net9.0 csproj 链接 `builder` 下全部 `Nls*.cs`，覆盖：
有效 GML/Lua IR 与 ParseResult、IR 往返、重复声明/参数、未声明读写、内建、partial tree、
真实 NTL/Dialogue 部分树、坏 span/未知 kind/坏结构、深度限制、语言不匹配、三个分析开关、
去重（数量与保留首条）、局部排序、NULL 入参、未知语言、前端失败后的恢复性。断言以 code、
severity、span 行/列、计数和去重后数量为准，而非仅「非空」。真实结果：

```
RESULT: OK checks=130 failures=0
```

退出码 0。

## 7. 未实现 / 待批准（BLOCKED 项）

- 未接入 CLI 子命令、编辑器协议、QuickFix/代码操作。
- 无类型系统、控制流/数据流、跨文件全局符号表、完整内建函数库、Lua 表/元表语义、GML 宏。
- `Phase=Conversion` 仅预留；转换阶段诊断尚未产生。
- 产品级统一诊断排序/去重/严重级别策略属于 Owner 决策（B-11 等），本切片**不宣称完成**，
  也不修改相关决策状态（C-01..C-08 仍 Proposed，B-03/B-10/B-11 仍阻塞）。
