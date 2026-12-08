# NLS Frontend（Task123–128 有界垂直切片）

状态：**Proposed 候选实现**。本文描述的是 P2-R9 落地的「前端边界 + 四个有界子集 + 统一 IR」，
不是任何语言的完整语法定义，也不构成对 GML / Lua / NTL / Dialogue 语言规范的批准。
四个前端都是**有界子集**：只接受本文列出的语法，其余构造以显式诊断拒绝或未实现（见第 8 节）。

- 源码：`builder/NlsCore.cs`、`builder/NlsGmlFrontend.cs`、`builder/NlsLuaFrontend.cs`、
  `builder/NlsNtlFrontend.cs`、`builder/NlsDialogueFrontend.cs`、`builder/NlsIr.cs`、
  `builder/NlsIrSerializer.cs`（`NetNamespace` 为 `Neutraled.Builder`）。
- 测试：`tools/nls-frontend-test.ps1`（88 checks）、`tools/nls-ir-test.ps1`（61 checks）。
- 边界：本切片不涉及编辑器/inlay/跳转/格式化，也不修改任何既有 builder 文件；IR 消费者是测试与
  Task129–134 的预留入口。

## 1. Task123 共用边界

| 类型 | 作用 |
| --- | --- |
| `NlsLanguage` | `Gml=0`、`Lua=1`、`Ntl=2`、`Dialogue=3`。 |
| `NlsLanguages` | `All`；`ToId` 返回 `gml/lua/ntl/dialogue`（未知为 `unknown`）；`TryParse` 接受 trim + 小写 id。 |
| `NlsSourceText` | `File`（相对或逻辑名，禁止主机绝对路径）、`Text`、`Language`。 |
| `NlsSpan` | `StartLine/StartColumn/EndLine/EndColumn`、`StartOffset/Length`（可选）。 |
| `NlsParseDiagnostic` | `Code`（kebab-case）、`Severity`（Error/Warning/Info）、`Message`、`Span`。 |
| `NlsSyntaxKind` / `NlsSyntaxNode` | 最小共享节点种类；节点含 `Kind`、`Span`、`Text`、`Value`、`Children`。 |
| `NlsFrontendResult` | `Ok`、`Language`、`Tree`、`Diagnostics`、`HasErrors`。 |
| `INlsFrontend` | `NlsLanguage Language { get; }` + `NlsFrontendResult Parse(NlsSourceText source)`。 |
| `NlsFrontendRegistry` | 构造时注册四个前端；`Frontends`、`Register`、`TryGet(NlsLanguage/string)`、`Parse`、`ParseAll`。 |
| `NlsLimits` | `MaxDepth=200`、`MaxDialogueLineLength=10000`、`MaxNtlLineLength=4096`、`MaxNtlCommands=500`。 |

### 1.1 Span 约定（必须按此实现消费者）

- **1-based** 行与列；**End 为开区间**：第 1 行第 1 列的单个字符是
  `StartLine=1, StartColumn=1, EndLine=1, EndColumn=2`。
- `StartOffset/Length` 是 **0-based UTF-16 偏移**，用于快速切片；**-1 表示未记录**（行式前端也总是记录）。
- 列按 UTF-16 code unit 计数，代理对按 2 列计。
- `IsUnset`：`StartLine<=0 || StartColumn<=0`；`IsMalformed`：`EndLine<StartLine` 或同行 `EndColumn<StartColumn`。
- `NlsSpan.AtStart` = `1:1-1:1`（`Length=0`），用于「无具体位置」的边界诊断。

### 1.2 诊断与分派约定

- 诊断码统一 kebab-case；`Ok=true` 当且仅当没有任何 Error 严重级别的诊断。
- `NlsFrontendRegistry.Parse`：`null` 源 → `nls-frontend-null-source`（`Language=Gml`）；
  非法枚举/未注册语言 → `nls-frontend-unknown-language`；其余按 `source.Language` 分派。
- 每个前端还会对语言不符的源返回 `nls-frontend-language-mismatch`（不会把 GML 文本当 Lua 解析）。
- `ParseAll` 按枚举顺序逐项返回结果；`null` 元素也产生失败结果而**不抛异常**。
- 重复注册同一语言抛 `ArgumentException`；`Register(null)` 抛 `ArgumentNullException`。

### 1.3 错误恢复策略

- **GML / Lua**：词法或语法首错即中止，返回 `Ok=false`、`Tree=null`、只含该错误（及其位置）的诊断。
- **NTL / Dialogue**：行式前端逐行继续，返回 `Ok=false` 但 `Tree` 保留可解析的部分节点，
  便于编辑器在不完整文件上工作；诊断可多条。

## 2. Task124 GML 有界子集

支持：

- `//` 行注释、`/* ... */` 块注释（注释作为 `Comment` 节点**合并进 Root 的子节点**，不进入嵌套块）。
- `function name(a, b) { ... }` → `FunctionDeclaration`，参数表为 `Parameters` + `Parameter`（`Text`=参数名）。
- `var x = expr;` → `VariableDeclaration`；`a.b = expr;` → `Assignment`（target 为 `Identifier`/`MemberExpression`）。
- `if (expr) { ... } else if (...) { ... } else { ... }` → `IfStatement` + `ElseIfClause`/`ElseClause` + `Block`。
- `return expr;` → `ReturnStatement`；函数调用 `foo(...)` → `CallExpression`（`Text`=被调名）；
  成员访问/链式调用；表达式语句必须以 `;` 结束。
- 字符串（`"..."`，支持 `\n \r \t \0 \" \\`，其他转义按字面）、数字（小数、`e/E` 指数）、标识符。
- 一元 `! - +`；二元 `|| && == != < > <= >= + - * / %`，优先级按
  `|| < && < 相等 < 比较 < + - < * / %`；括号分组。

拒绝并报诊断（首错中止）：

| 诊断码 | 触发 |
| --- | --- |
| `nls-gml-unterminated-string` | 字符串在行尾/EOF 前未闭合。 |
| `nls-gml-unterminated-comment` | `/*` 未闭合。 |
| `nls-gml-unbalanced-bracket` | 多余的 `}`/`)`/`]`。 |
| `nls-gml-illegal-character` | 词法表之外的字符（如 `@`）。 |
| `nls-gml-unexpected-token` / `nls-gml-unexpected-end-of-file` | 语法不匹配 / 期望 token 时已到 EOF（例如缺 `;`）。 |
| `nls-gml-unsupported-construct` | `while/for/do/repeat/switch/case/default/with/break/continue/try/catch/throw/enum/new/delete/globalvar/static/exit/macro`。 |
| `nls-gml-invalid-assignment-target` | `1 = 2;` 之类。 |
| `nls-gml-depth-limit` | 嵌套（块/参数表/调用/分组）超过 `NlsLimits.MaxDepth=200`。 |

## 3. Task125 Lua 有界子集

**独立实现**：`NlsLuaFrontend` 有自己的 lexer/parser，不复用 GML 的词法或优先级代码；
两类语法不混在一个实现里。

支持：

- `--` 行注释、`--[[ ... ]]` / `--[=[ ... ]=]` 长注释；`[[...]]`、`[=[...]=]` 长字符串。
- 单引号与双引号字符串（`\n \r \t \0 \a \b \f \v \\ \" \'`）。
- `local x = expr` → `VariableDeclaration`；赋值；`function name(...) ... end`（含 `...` 参数，
  `Parameter` 的 `Text`=`"..."`）。
- `if expr then ... elseif ... else ... end` → `IfStatement` + `ElseIfClause`/`ElseClause` + `Block`。
- `return [expr] [;]`；函数调用/成员访问；`nil/true/false` → `NilLiteral`/`BooleanLiteral`。
- 运算符 `or and == ~= < > <= >= .. + - * / % ^ #`（含一元 `not/-/#`；`..` 与 `^` 右结合）。

拒绝并报诊断：

| 诊断码 | 触发 |
| --- | --- |
| `nls-lua-unterminated-string` | 短字符串未闭合。 |
| `nls-lua-unterminated-long-bracket` | `[[`/`[=[` 长字符串或长注释未闭合。 |
| `nls-lua-unterminated-comment` | 长注释未闭合。 |
| `nls-lua-unexpected-end` | 语句位置出现 `end/else/elseif`（例如顶层单独的 `end`）。 |
| `nls-lua-unexpected-token` / `nls-lua-unexpected-end-of-file` | 语法不匹配 / 缺 `then`、`end`。 |
| `nls-lua-unsupported-construct` | `while/for/repeat/until/do/break/goto/in`、表构造 `{ }`、`local function`。 |
| `nls-lua-illegal-character` | 词法表之外的字符。 |
| `nls-lua-invalid-assignment-target` | 赋值目标不是变量/成员。 |
| `nls-lua-depth-limit` | 嵌套超过 200。 |

### 3.1 与 GML 的语法差异处理

| 维度 | GML | Lua |
| --- | --- | --- |
| 块 | `{ }` | `then ... end` / `function ... end` |
| 语句结束 | 必须 `;`（除块/if/function 等复合语句） | 无分号，换行/关键字分隔（`return` 后可跟 `;`） |
| 注释 | `//`、`/* */` | `--`、`--[[ ]]` |
| 假值/空值 | 无 `nil` 字面量 | `nil`（`NlsIrKind.Nil`） |
| 不等 | `!=` | `~`= |
| 字符串 | 仅双引号 | 单/双引号 + 长括号 |
| 块起始关键字 | `if (cond)` + `{` | `if cond then` + `end` |

## 4. Task126 NTL 前端

### 4.1 规范检索结论

**仓库内没有正式 NTL 语言规范**（无 `NLS`/`ntl` 语言文档、无 `.ntl` 语法定义）。
找到的唯一被文档与实现双证实的 NTL 文本格式是控制台命令脚本 **`.ntlcmd`**：

- `docs/CONSOLE.md:226-244`：Script Format (.ntlcmd)，`#` / `//` 行注释；示例 `log`/`goto`/`sleep`/`exec`；
  省略扩展名自动补 `.ntlcmd`；**每文件上限 500 行**。
- `docs/API_REFERENCE.md:1547-1560`：同一格式 + 路径解析顺序。
- `api/ntl_console_run.gml:5-30`：真实读取脚本、按行执行；`:47-57` 计数并作 `_ran > 500` 截断。
- `api/ntl_console_exec.gml:8-25`：命令名/参数按第一个空格切分；命令名不含 `:` 时转小写（mod 命令
  `modid:cmd` 保留大小写）。

### 4.2 候选实现（有界）

- 每行一条命令；`#` 或 `//` 开头（允许前导空白）→ `Comment`。
- 空行/全空白 → `BlankLine`；CRLF 兼容；末尾换行不产生幽灵空行。
- 命令名 = 第一个空白分隔 token，规则 `[A-Za-z_][A-Za-z0-9_:.-]*`；其余 `Trim()` 后作为 `Value`（保留原文）。
- 命令节点 `CommandStatement`（`Text`=命令名，`Value`=参数），span 覆盖 trim 后的内容。
- 诊断：`nls-ntl-invalid-command-name`、`nls-ntl-control-character`（`<0x20` 且非 `\t`）、
  `nls-ntl-line-too-long`（>4096，跳过该行节点）、`nls-ntl-command-limit`（第 501 条起仅一次
  **Warning**，与运行时「最多 500 行、之后跳过」一致，不是 Error）。
- **未实现**：`key: value`、`section { }` 候选语法（仓库证据不支持它们）；命令语义校验、
  `eval` 表达式、变量插值、`alias` 展开。本文档声明：如果未来出现正式 NTL 规范，应以规范为准替换
  本候选实现，而不是把它当作既定语言。

## 5. Task127 Dialogue 前端

### 5.1 检索结论（无正式规范，有真实约定证据）

仓库内没有对话脚本语言规范；证据是 DELTARUNE 原版对话约定与 Neutraled 的既有处理：

- `docs/AGENT_PROTOCOL.md:120`：运行时槽位示例 `"msg": ["* KRIS!/", ...]`、`"choice": ["Yes","No"]`
  （`* ` 开头、`/` 结尾、选项数组）。
- `docs/MER_TRANSLATION.md:61-75`：`\F<character>`（说话人）/`\E<character>`（表情）控制码**跨行携带**；
  覆盖文本示例 `\Fs\E2 * 嘿，你这是冰淇淋摊吗？/`。
- `mapedit/README.md:119,122`：`\M*`、`\E*`、`\c*`、`~N`、`\C2` 等控制码清理、
  `& ` 行内换行显示为 ` / `、`%` 参数模板。
- `mapedit/src/ntl-mapedit/VanillaDialogueEditDialog.cs:24`（Raw 文本保留 `\F/\E/&/%` 控制码）、
  `:96-98`（`FaceCodeRx = new(@"\\[FE].", Compiled)`，说明 `\F/\E` 是独立控制码）。

### 5.2 有界实现

逐行，保留每行源位置（1-based，span 覆盖 trim 后内容）：

- 空行/全空白 → `BlankLine`。
- `*` 开头 → `SpeakerLine`（`Text`=整行 trim 文本，`Value`=去掉首个 `*` 后 `TrimStart` 的内容）。
- `[` 开头 → 必须以 `]` 结束，否则 `nls-dialogue-unterminated-bracket`（不产生节点）；
  合法 → `OptionLine`（`Value`=括号内文本）。
- `/` 开头 → `ControlLine`（`Value`=去掉 `/` 后 `Trim()`）。
- 其余 → `TextLine`（`Text`=`Value`=trim 后原文；`\F/\E/\M/\c`、`&`、`%`、`/` 等内联码**原样保留**）。
- 诊断：`nls-dialogue-unterminated-bracket`、`nls-dialogue-control-character`（`<0x20` 且非 `\t`）、
  `nls-dialogue-line-too-long`（>10,000 字符，跳过该行节点）。

**未实现**：`\F/\E` 的语义解析与跨行状态机、`\C1/\C2` 选项嵌入语义、`%` 参数模板展开、
`&` 换行/分页语义、`msg[]`/`choice[]` 槽位结构、条件分支（msc/flag）。本前端只做**行分类与源位置**，
不做对话语义执行。

## 6. Task128 统一 IR

### 6.1 类型

- `NlsIrKind`：`Unknown=0, Root, Function, Parameters, Parameter, Block, Variable, Assignment, If, ElseIf,
  Else, Return, Call, Identifier, String, Number, Boolean, Nil, Binary, Unary, Member, Expression, Comment,
  Command, Text, Speaker, Option, Control, Blank`。
- `NlsIrKinds`：`ToId`/`TryParse`（`else-if` 等 kebab-case id；`unknown` 只出不进）、
  `IsNamedKind`（`Function/Parameter/Variable/Identifier/Member/Call/Command`）。
- `NlsIrUnit`：`Kind`、`Span`、`SourceLanguage`、`Name?`、`Value?`、`Children`、`Attributes`
  （`Dictionary<string,string>`，ordinal 序）。`Name` 来自语法节点的 `Text`，`Value` 来自 `Value`；
  `Attributes["syntaxKind"]` 记录原始 `NlsSyntaxKind` 名称。
- `NlsIrDocument`：`SourceFile`、`Language`、`Diagnostics`、`Units`。
- `NlsIrMapper.Map(NlsSourceText?, NlsFrontendResult?)`：复制诊断；`Tree!=null` 时生成一个根 unit。
  **四个前端全部映射到 IR**（GML/Lua/NTL/Dialogue），没有「已声明但未映射」的前端。

### 6.2 确定性 JSON（`NlsIrSerializer`）

- `FormatName="ntl-nls-ir"`、`FormatVersion=1`；2 空格缩进、`\n` 换行、无 `\r`。
- 顶层字段顺序固定：`format, version, language, sourceFile, diagnostics, units`；
  unit 字段顺序固定：`kind, span, sourceLanguage, name, value, attributes, children`。
- `attributes` 按 `StringComparer.Ordinal` 排序，逐行一个键值；`span` 恒为单行内联对象；
  空数组写 `[]`、空 attributes 写 `{}`；`null` 的 name/value 写 `null`。
- 转义：`\" \\ \b \f \n \r \t` 与 `U+0000–U+001F` 的 `\uXXXX`；其余字符原样输出 UTF-8。
- 同一文档两次 `Serialize` 字节相同（测试断言）。

示例：

```json
{
  "format": "ntl-nls-ir",
  "version": 1,
  "language": "gml",
  "sourceFile": "sample.gml",
  "diagnostics": [],
  "units": [
    {
      "kind": "root",
      "span": { "startLine": 1, "startColumn": 1, "endLine": 3, "endColumn": 1, "startOffset": 0, "length": 42 },
      "sourceLanguage": "gml",
      "name": null,
      "value": null,
      "attributes": { "syntaxKind": "Root" },
      "children": []
    }
  ]
}
```

- `Deserialize`：读回自身输出；未知字段**忽略**（为 Task129–134 的扩展预留）；`null` 抛
  `ArgumentNullException`；坏 JSON、`format`/`version` 不符、未知 `kind`、未知 `severity`
  抛 `NlsIrFormatException`；unit 缺失 `sourceLanguage` 时回退文档 `language`。

### 6.3 校验与遍历

- `NlsIrValidator.Validate(document)` / `ValidateUnit(unit)`：`Validate(null)` 抛异常；
  `ValidateUnit(null)` 返回空列表。诊断码：
  `nls-ir-unknown-kind`（`Unknown` 或未定义值）、`nls-ir-empty-span`（`IsUnset`）、
  `nls-ir-invalid-span`（`IsMalformed`）、`nls-ir-depth-limit`（depth > 200，根 depth=1）、
  `nls-ir-missing-name`（命名 kind 缺 `Name`）。
- `NlsIrWalker`：`Walk(unit|document, visitor)`（显式栈前序）、`CountUnits`、`Enumerate(unit, kind?)`、
  `FindFirst`、`MaxDepth`；`null` unit 为 no-op，`null` visitor 抛异常。
- `INlsIrVisitor` / `NlsIrCollectingVisitor`：Task129–134 的非空消费者入口；测试直接调用
  walker/serializer/validator（不是仅声明的空类型）。

## 7. 测试

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/nls-frontend-test.ps1   # RESULT: OK checks=88 failures=0
powershell -NoProfile -ExecutionPolicy Bypass -File tools/nls-ir-test.ps1         # RESULT: OK checks=61 failures=0
```

- 前端脚本：registry 9、GML 25、Lua 19、NTL 12、Dialogue 12、IR 映射 10（共 88 checks），
  覆盖有效/无效/边界/位置断言；退出码 0/1（2=找不到 dotnet）。
- IR 脚本：确定性/字段顺序/转义/往返/未知字段/错误/validator/walker/跨语言映射（共 61 checks）。
- 两脚本都用临时 net9.0 单文件项目链接 `builder/Nls*.cs` + 内嵌 Program.cs，
  `dotnet run -c Release`，末行 `RESULT: OK checks=N failures=0`；**脚本文件保持纯 ASCII**
  （PowerShell 5 对无 BOM 脚本按 ANSI 解码，非 ASCII 会损坏内嵌 C#）。

## 8. 未实现/不支持清单（汇总）

- GML：`while/for/do/repeat/switch/with/break/continue/try/enum/new/delete/globalvar/macro` 等；
  无类型注解、无 `#region`、无模板字符串、无完整表达式（仅上述二元/一元集合）。
- Lua：`while/for/repeat`、表构造、`local function`、方法定义 `function a:b()`、多返回值、
  `do` 块、`goto`、`#` 仅作一元长度（表长度语义未建模）。
- NTL：`key: value`/section 候选语法、命令语义、`alias` 展开、`eval` 表达式、变量插值。
- Dialogue：控制码语义与跨行状态、`%` 参数展开、选项嵌入语义、条件分支、多文件消息链。
- IR：不对语法做语义分析、不做类型检查；`NlsIrKind` 只覆盖已映射的节点种类。

## 9. 决定与偏离记录

1. **NTL 采用 `.ntlcmd` 证据格式**，而非提示中的 `key: value`/`section { }` 候选语法——因为仓库存在
   文档 + GML 实现双重证据（第 4.1 节）；已在源码 XML 注释与本文档标注 Proposed。
2. **Dialogue 采用行式分类**（文本/说话/选项/控制/空行），因为证据只支持这些约定；不做对话语义执行。
3. **四个前端全部映射到 IR**（要求是 GML/Lua + 至少一个），多出的映射由测试实际消费。
4. **错误恢复策略有意不一致**：GML/Lua 首错中止（`Tree=null`），NTL/Dialogue 保留部分树；
   理由是前者是结构性语法，后者是行式文本，编辑器需要部分结果。
5. **`.ntlcmd` 第 501 条起是 Warning**：运行时行为是跳过而非拒绝，故不用 Error。
6. 本切片**未修改任何既有文件**；未新增 NuGet 依赖；未跑网络；构建/测试产物不进版本库。
