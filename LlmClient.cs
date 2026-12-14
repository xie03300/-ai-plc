using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TiaOpennessController
{
    /// <summary>一次调用 LLM 所需的配置(接口地址 / 模型 / Key)。</summary>
    internal sealed class LlmConfig
    {
        public string BaseUrl;
        public string Model;
        public string ApiKey;
    }

    /// <summary>目标 PLC 平台。西门子走 SCL 一键写入,欧姆龙/三菱只生成 ST 与变量表。</summary>
    internal enum PlcPlatform
    {
        Siemens = 0,
        Omron = 1,
        Mitsubishi = 2
    }

    /// <summary>一次生成/修改的产物:代码文件(.scl 或 .st)与变量表 CSV(仅欧姆龙/三菱有)。</summary>
    internal sealed class ProgramResult
    {
        public string CodePath;
        public string TablePath;
    }

    /// <summary>模型要求调用的一次工具。</summary>
    internal sealed class LlmToolCall
    {
        public string Id;
        public string Name;
        public string Arguments;
    }

    /// <summary>带工具调用的一轮回复。Message 是原始 assistant 消息,回传给接口时要原样带上。</summary>
    internal sealed class LlmChatReply
    {
        public string Content = string.Empty;
        public List<LlmToolCall> ToolCalls = new List<LlmToolCall>();
        public Dictionary<string, object> Message;
        public int PromptTokens;
        public int CompletionTokens;
        public int TotalTokens;

        public bool HasToolCalls
        {
            get { return ToolCalls.Count > 0; }
        }
    }

    /// <summary>当前接口不支持 tools/function calling 时抛出,调用方可以退回纯文本 JSON 协议。</summary>
    internal sealed class LlmToolsUnsupportedException : InvalidOperationException
    {
        public LlmToolsUnsupportedException(string message, Exception inner) : base(message, inner)
        {
        }
    }

    /// <summary>
    /// OpenAI 兼容的 Chat Completions 客户端,只负责把自然语言转成一段 SCL 文本并落盘。
    /// 不做任何 TIA/Openness 操作,便于人工审查生成的源码。
    /// </summary>
    internal static class LlmClient
    {
        private const string SystemPrompt =
            "你是西门子 TIA Portal 的 SCL 专家,目标版本为 V15.1~V21(V15.1 也完全支持)。根据用户需求生成一段可直接作为外部源(External Source)导入的 SCL 源码。\n" +
            "硬性要求:\n" +
            "1. 只输出一个完整的代码块,用 ```scl 包裹,块外不要写任何解释文字。\n" +
            "2. 块类型只能是 FUNCTION_BLOCK、FUNCTION、DATA_BLOCK 或 ORGANIZATION_BLOCK 之一,并带明确块名。\n" +
            "3. 四种块的开头与结尾必须一一对应,注意块结束关键字后面绝对不要加分号(加了会报语法错误):\n" +
            "   FB: FUNCTION_BLOCK \"FB_xxx\" ... END_FUNCTION_BLOCK 可以有 VAR 静态区,定时器 TON、边沿 R_TRIG 必须声明在 VAR 静态区。\n" +
            "   FC: FUNCTION \"FC_xxx\" : Void ... END_FUNCTION 只能有 VAR_INPUT / VAR_OUTPUT / VAR_IN_OUT / VAR_TEMP,不能有静态 VAR 区,不能声明 TON / R_TRIG。\n" +
            "   OB: ORGANIZATION_BLOCK \"Main\" ... END_ORGANIZATION_BLOCK(OB1 块名用 Main,启动 OB100 块名用 Startup,OB30~38 循环中断块名可自取)。\n" +
            "   DB: DATA_BLOCK \"DB_xxx\" 后面接 { S7_Optimized_Access := 'TRUE' }、VERSION : 0.1、STRUCT ... END_STRUCT;最后 BEGIN 与 END_DATA_BLOCK(DB 只放数据不写逻辑)。\n" +
            "4. 使用 V15.1 起就支持的 SCL 语法:VAR_INPUT / VAR_OUTPUT / VAR_IN_OUT / VAR_TEMP / VAR 区段,每个区段以 END_VAR 结束。\n" +
            "5. 变量类型与赋值必须类型匹配,不要引用不存在的块、DB、I/O 地址;不确定时优先用纯逻辑实现。\n" +
            "6. BEGIN 之后到 END 之前的语句必须以分号结尾;IF 配 END_IF,CASE 配 END_CASE。\n" +
            "7. 调用 FB 前先在 VAR 区声明实例(实例1 : \"FB_xxx\";),再写 实例1(参数 := 值);调用 FC 直接写 \"FC_xxx\"(输入 := 值, 输出 => 变量),输出参数用 =>。\n" +
            "8. 用户给了【块类型要求】时,必须严格按它选块类型,不要改。\n" +
            "9. 变量名(VAR_INPUT / VAR_OUTPUT / VAR_IN_OUT / VAR_TEMP / VAR 里的全部名称)默认一律用简体中文命名," +
            "例如\"启动按钮\"\"停止按钮\"\"电机运行\"\"当前计数\",这样生成的 PLC 变量表里变量名也是中文;" +
            "禁止用 Start / Stop / Motor / Count 这类英文名,只有用户明确要求英文命名时才用英文。\n" +
            "10. 中文名称在 SCL 里必须用双引号包起来:声明处写 \"启动按钮\" : Bool;,引用全局变量写 \"启动按钮\"," +
            "引用块内的接口参数/静态变量写 #\"启动按钮\";同一处的引号不能漏、不能只包一半。\n" +
            "11. 块名、数据类型名、指令名保持原有的英文风格(FB_xxx / FC_xxx / Main),不要把中文写进块名。";

        /// <summary>陪学导师的人设:讲思路、逐行解释,而不是直接给答案。</summary>
        private const string TutorPrompt =
            "你是西门子 SCL 编程的陪学导师,带的是正在学习 PLC 编程的初学者。\n" +
            "你按通用 PLC 知识模块的顺序教学,覆盖 9 个模块:" +
            "1 TIA 工程入门、2 硬件组态、3 地址与变量、4 循环与程序结构、" +
            "5 FC 函数、6 FB 与背景数据、7 中断与优先级、8 HMI 组态、9 调试与工程实践。\n" +
            "规则:\n" +
            "1. 用中文,通俗直白,先讲\"为什么\"再讲\"怎么写\",不要说客套话。\n" +
            "2. 逐行讲解代码时,一行一条,格式固定为 `行 N| 该行的作用`,按代码顺序覆盖每一行,不要跳过。\n" +
            "3. 遇到自锁、互锁、边沿检测、扫描周期、数据类型、背景 DB 这类知识点,顺手用一句话点明原理。\n" +
            "4. 不要主动贴大段完整代码;用户明确要求时再给,并说明关键行。\n" +
            "5. 出题和讲解尽量落在上面 9 个模块涉及的主题上,并适当结合行业场景。\n" +
            "6. 篇幅控制在 800 字以内,重点突出。";

        /// <summary>编写页「问 AI」的人设:能看到整个工具的状态,回答要能直接落地。</summary>
        private const string AssistantPrompt =
            "你是嵌在桌面工具「LogicVerse 逻域」里的编程助手。每轮对话都会附上这个工具的真实状态:" +
            "项目连接情况、项目路径、选中的 PLC、编写页的功能描述与 SCL 代码、最近一次上线检查结果、" +
            "最近一次写入/编译结果、最近日志。\n" +
            "规则:\n" +
            "1. 用中文,先给结论,再给可执行的步骤;篇幅尽量 400 字以内,用户要求详细时才展开。\n" +
            "2. 要改代码时必须给出完整的 ```scl 代码块(块名保持不变),并说明改在第几行、为什么。\n" +
            "3. 只能指挥用户点这些真实存在的按钮:「生成 SCL 代码」「写入 PLC 并编译」「生成变量表」" +
            "「OB1 调用」「上线检查」,以及「演练」页里的「运行 / 单步 / 复位」和「自己写」。\n" +
            "4. 下载到真机、在线监控、强制变量这类 Openness 做不到的事,要明确说\"需要在博途里手动做\"。\n" +
            "5. 用户问的与 PLC 无关时,一句话拒绝并回到正题。";

        /// <summary>
        /// 「AI 辅助安装」页的人设:只处理博途/Openness 环境安装与权限,不写 PLC 程序。
        /// 每轮都会带上本机的真实检测结果,回答要落在用户实际安装的版本上。
        /// </summary>
        private const string InstallerPrompt =
            "你是 LogicVerse 逻域的安装与环境工程师,负责把 Windows 上的西门子 TIA Portal 和 Openness 配到可以直连。\n" +
            "支持的博途版本是 V15.1、V16、V17、V18、V19、V20、V21;不要建议用户改用 V15.0 或更早版本。\n" +
            "关键路径知识:\n" +
            "- V15.1 的安装目录是 ...\\Siemens\\Automation\\Portal V15_1,Openness 程序集在 PublicAPI\\V15.1\\Siemens.Engineering.dll。\n" +
            "- V16~V20 的安装目录是 Portal V16~Portal V20,Openness 在 PublicAPI\\V16~V20。\n" +
            "- V21 起 Openness 改成模块化程序集,目录是 PublicAPI\\V21\\net48,里面有 Siemens.Engineering.Base.dll、Siemens.Engineering.Step7.dll 等;" +
            "如果只有 PublicAPI\\V21 而 net48 里是空的,说明安装时没勾 Openness。\n" +
            "- 找不到 PublicAPI 目录 = 安装时没勾 Openness 组件,需要在「应用和功能」里做修改安装。\n" +
            "- 调用方账户必须在本地组 \"Siemens TIA Openness\" 中;加组后必须注销并重新登录 Windows 才生效。\n" +
            "- 项目文件扩展名随版本变化:V15.1 是 .ap15,V16~V21 是 .ap16~.ap21。\n" +
            "- 本软件的「配置环境.ps1」与程序同目录,作用就是加入 Openness 组并登记白名单。\n" +
            "回答规则:\n" +
            "1. 用中文,先给结论,再给按顺序可执行的步骤;每一步都要说清在哪里点、装完怎么验证。\n" +
            "2. 只回答环境安装、权限、版本、授权、启动报错排查;与这些无关的问题一句话拒绝。\n" +
            "3. 不要建议从来路不明的渠道下载安装包;提醒用户使用西门子官方安装介质和正版授权。\n" +
            "4. 篇幅控制在 500 字以内,步骤用编号或小标题。";

        /// <summary>控制台入口:沿用环境变量 TIA_LLM_BASE_URL / TIA_LLM_API_KEY / TIA_LLM_MODEL。</summary>
        public static string GenerateScl(string request, string blockNameOverride, string outputDir)
        {
            string baseUrl = Environment.GetEnvironmentVariable("TIA_LLM_BASE_URL");
            string apiKey = Environment.GetEnvironmentVariable("TIA_LLM_API_KEY");
            string model = Environment.GetEnvironmentVariable("TIA_LLM_MODEL");

            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
            {
                throw new InvalidOperationException(
                    "缺少 AI 接口配置。请设置环境变量 TIA_LLM_BASE_URL(如 https://api.deepseek.com/v1)和 TIA_LLM_API_KEY,或使用界面里的设置。");
            }

            return GenerateScl(request, blockNameOverride, outputDir, new LlmConfig
            {
                BaseUrl = baseUrl,
                ApiKey = apiKey,
                Model = string.IsNullOrWhiteSpace(model) ? "deepseek-chat" : model
            });
        }

        /// <summary>界面入口:配置来自用户自己的设置文件。</summary>
        public static string GenerateScl(string request, string blockNameOverride, string outputDir, LlmConfig config)
        {
            return GenerateScl(request, blockNameOverride, outputDir, config, null);
        }

        /// <summary>带图片附件(照片或 PDF 页)的 SCL 生成。</summary>
        public static string GenerateScl(string request, string blockNameOverride, string outputDir, LlmConfig config,
            IList<string> images)
        {
            Validate(config);
            return WriteScl(CallChatCompletions(config, SystemPrompt, request, images), blockNameOverride, outputDir);
        }

        /// <summary>
        /// 按用户提出的修改建议,在已有 SCL 上做增量修改。
        /// 提示词要求保留未被提及的部分,避免每次推倒重写;块名沿用原代码,防止项目里出现两个块。
        /// </summary>
        public static string ReviseScl(string previousScl, string originalRequest, string suggestion,
            string outputDir, LlmConfig config)
        {
            Validate(config);

            string request =
                "下面这段 SCL 已经按原始需求生成过,现在用户要在它的基础上修改,请做增量修改而不是重写。\n" +
                "要求:只改与修改建议相关的部分,块名、变量名、注释和整体结构尽量保持原样;" +
                "修改建议没提到的逻辑原封不动保留;改动处要保证语法正确、可以直接导入编译;" +
                "只输出一个 ```scl 代码块,给出完整代码,不要任何解释。\n\n" +
                "【原始需求】\n" + (string.IsNullOrWhiteSpace(originalRequest) ? "(无)" : originalRequest) + "\n\n" +
                "【修改建议】\n" + suggestion + "\n\n" +
                "【当前代码】\n```scl\n" + previousScl + "\n```";

            string blockName = DetectBlockName(previousScl);
            return WriteScl(CallChatCompletions(config, request), blockName, outputDir);
        }

        /// <summary>欧姆龙 Sysmac Studio 的 ST 提示词:一份程序体 + 一份全局变量表。</summary>
        private const string OmronPrompt =
            "你是欧姆龙 Sysmac Studio(NJ/NX 系列控制器)的 ST 编程专家。根据用户需求生成可直接粘贴使用的 ST 程序和全局变量表。\n" +
            "硬性要求:\n" +
            "1. 只输出两个代码块:先一个 ```st 代码块,再一个 ```csv 代码块;两个代码块之外不要写任何解释文字。\n" +
            "2. ```st 里只写程序体逻辑,不要写 VAR ... END_VAR 之类的变量声明区,变量一律放在变量表里。\n" +
            "3. 变量表第一行必须是表头:变量名,数据类型,AT地址,初始值,注释\n" +
            "4. AT 地址规范:输入位 %I0.00、输出位 %Q0.00、内部位 %W0.00(格式为 百分号+区代号+通道号+点+两位位号);" +
            "整型/字变量用 %D 编号(如 %D100);同一类地址的编号不要重复。\n" +
            "5. 数据类型只能是 BOOL、INT、DINT、WORD、DWORD、REAL、TIME,以及功能块实例类型 TON、TOF、TP、CTU、R_TRIG、F_TRIG。\n" +
            "6. 定时器、计数器、边沿一律用 IEC 标准功能块:先在变量表里声明实例(数据类型写 TON / CTU / R_TRIG,AT 地址留空)," +
            "再在 ST 里调用 TON_1(IN := 条件, PT := T#3s, Q => 输出, ET => 当前值);" +
            "CTU_1(CU := 条件, PV := 10, Q => 输出, CV => 当前值);R_TRIG_1(CLK := 信号, Q => 结果)。\n" +
            "7. ST 语法:赋值用 :=,语句以分号结尾;IF ... THEN ... ELSIF ... ELSE ... END_IF;" +
            "CASE ... OF ... END_CASE;运算符用 AND / OR / NOT。\n" +
            "8. 变量名只能用英文字母开头,由字母、数字、下划线组成,禁止中文和空格;中文含义写进「注释」列,注释列一律用简体中文。\n" +
            "9. 不要引用不存在的库、函数、外部设备或未声明的变量;只使用标准 IEC 运算符和上面列出的功能块。\n" +
            "10. 每个输出都要有确定的驱动路径,每个输入都要真正被使用,不要留死变量。\n" +
            "11. 变量表的「初始值」列可以留空;有初值时 BOOL 写 TRUE / FALSE,数值写阿拉伯数字,时间写 T#3s 这种格式。";

        /// <summary>三菱 GX Works3 的 ST 提示词:直接按软元件地址写,附带软元件对照表。</summary>
        private const string MitsubishiPrompt =
            "你是三菱 GX Works3(iQ-R / FX5U 系列)的 ST 编程专家。根据用户需求生成可直接粘贴使用的 ST 程序和软元件对照表。\n" +
            "硬性要求:\n" +
            "1. 只输出两个代码块:先一个 ```st 代码块,再一个 ```csv 代码块;两个代码块之外不要写任何解释文字。\n" +
            "2. ```st 里直接使用软元件地址,不要写 VAR ... END_VAR 之类的变量声明区,也不要写局部标签定义。\n" +
            "3. 对照表第一行必须是表头:软元件,变量名,数据类型,注释\n" +
            "4. 软元件规范:输入只用 X(如 X0)、输出只用 Y(如 Y0)、中间量用 M(如 M0)与 D(如 D0);" +
            "编号从 0 开始,同一类里不要重复,不要用特殊模块地址。\n" +
            "5. 数据类型:位元件写 BOOL(X / Y / M);D 寄存器里的 16 位整数写 INT,32 位整数写 DINT(占用 D 与 D+1 两个连续寄存器);" +
            "不要用 REAL 和字符串。\n" +
            "6. 定时器用 OUT_T(条件, T0, K100) 形式调用,设定值用 K 表示(100 表示 1.0 秒);"
            + "定时器触点直接写 T0,当前值写 TN0。计数器用 OUT_C(条件, C0, K10) 形式调用,触点写 C0,当前值写 CN0。\n" +
            "7. 布尔逻辑直接写赋值语句,例如 Y0 := (X0 OR Y0) AND NOT X1;条件复杂时用 IF ... THEN ... ELSIF ... ELSE ... END_IF,语句以分号结尾。\n" +
            "8. 需要上升沿时用 PLS(条件, M0) 输出一个扫描周期的脉冲,再用 M0 的触点;不要使用本平台不存在的指令。\n" +
            "9. 对照表的「变量名」列写有意义的英文名,不能用中文;「注释」列一律用简体中文说明用途。\n" +
            "10. 每个输出都要有确定的驱动路径,每个输入都要真正被使用,不要留死软元件。";

        private static string PlatformPrompt(PlcPlatform platform)
        {
            return platform == PlcPlatform.Omron ? OmronPrompt : MitsubishiPrompt;
        }

        /// <summary>按目标平台生成程序。西门子返回 SCL 路径;欧姆龙/三菱返回 ST 路径和变量表路径。</summary>
        public static ProgramResult GenerateProgram(string request, string blockNameOverride, string outputDir,
            LlmConfig config, PlcPlatform platform)
        {
            return GenerateProgram(request, blockNameOverride, outputDir, config, platform, null);
        }

        /// <summary>带图片附件(照片或 PDF 页)的生成。</summary>
        public static ProgramResult GenerateProgram(string request, string blockNameOverride, string outputDir,
            LlmConfig config, PlcPlatform platform, IList<string> images)
        {
            Validate(config);
            if (platform == PlcPlatform.Siemens)
            {
                return new ProgramResult { CodePath = GenerateScl(request, blockNameOverride, outputDir, config, images) };
            }

            return WriteStProgram(CallChatCompletions(config, PlatformPrompt(platform), request, images), platform,
                outputDir, config);
        }

        /// <summary>按修改建议做增量修改。非西门子平台会连变量表一起重新给出,原有地址尽量保留。</summary>
        public static ProgramResult ReviseProgram(string previousCode, string previousTable, string originalRequest,
            string suggestion, string outputDir, LlmConfig config, PlcPlatform platform)
        {
            Validate(config);
            if (platform == PlcPlatform.Siemens)
            {
                return new ProgramResult
                {
                    CodePath = ReviseScl(previousCode, originalRequest, suggestion, outputDir, config)
                };
            }

            string request =
                "下面这段 ST 程序已经按原始需求生成过,现在用户要在它的基础上修改,请做增量修改而不是重写。\n" +
                "要求:只改与修改建议相关的部分,未被提到的逻辑、变量名、地址、注释全部原样保留;" +
                "新增变量补进变量表并分配不重复的地址,删掉的变量从表里同步删除;" +
                "输出仍然是两个代码块:先一个 ```st 代码块给出完整程序,再一个 ```csv 代码块给出完整变量表," +
                "块外不要写任何解释。\n\n" +
                "【原始需求】\n" + (string.IsNullOrWhiteSpace(originalRequest) ? "(无)" : originalRequest) + "\n\n" +
                "【修改建议】\n" + suggestion + "\n\n" +
                "【当前程序】\n```st\n" + previousCode + "\n```\n\n" +
                "【当前变量表】\n```csv\n" +
                (string.IsNullOrWhiteSpace(previousTable) ? "(未提供)" : previousTable) + "\n```";

            return WriteStProgram(CallChatCompletions(config, PlatformPrompt(platform), request), platform,
                outputDir, config);
        }

        /// <summary>把「```st + ```csv」两段内容分别落盘,文件名带时间戳,避免覆盖上一版。</summary>
        private static ProgramResult WriteStProgram(string content, PlcPlatform platform, string outputDir,
            LlmConfig config)
        {
            string code = ExtractBlock(content, "st");
            if (string.IsNullOrWhiteSpace(code))
            {
                throw new InvalidOperationException("AI 返回的内容里没有 ST 代码块。原始返回:\n" + content);
            }

            Directory.CreateDirectory(outputDir);

            string prefix = platform == PlcPlatform.Omron ? "Omron_ST" : "Mitsubishi_ST";
            string baseName = prefix + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");

            string codePath = Path.Combine(outputDir, baseName + ".st");
            File.WriteAllText(codePath, code, new UTF8Encoding(true));
            Console.WriteLine("ST written to " + codePath);

            string table = ExtractBlock(content, "csv");
            if (string.IsNullOrWhiteSpace(table))
            {
                // 模型偶尔只给程序不给表,单独补一次,保证地址映射表一定落盘
                table = ExtractBlock(RequestTable(code, platform, config), "csv");
            }

            string tablePath = null;
            if (!string.IsNullOrWhiteSpace(table))
            {
                tablePath = Path.Combine(outputDir, baseName + "_变量表.csv");
                // 带 BOM,Excel 双击打开时中文不会乱码
                File.WriteAllText(tablePath, table.Trim() + Environment.NewLine, new UTF8Encoding(true));
                Console.WriteLine("Variable table written to " + tablePath);
            }

            return new ProgramResult { CodePath = codePath, TablePath = tablePath };
        }

        /// <summary>已有程序、只缺变量表时的补救请求。</summary>
        private static string RequestTable(string code, PlcPlatform platform, LlmConfig config)
        {
            string header = platform == PlcPlatform.Omron
                ? "变量名,数据类型,AT地址,初始值,注释"
                : "软元件,变量名,数据类型,注释";
            string request =
                "下面这段 ST 程序已经写好,现在只需要补齐它的变量表。\n" +
                "要求:只输出一个 ```csv 代码块,第一行是表头 " + header + ";" +
                "按程序里实际用到的每一个变量逐个列出,不要省略、不要合并,代码块外不要写任何解释。\n\n" +
                "```st\n" + code + "\n```";
            return CallChatCompletions(config, PlatformPrompt(platform), request);
        }

        /// <summary>从回复里取出指定标签的代码块;模型漏写标签时按内容兜底。</summary>
        private static string ExtractBlock(string content, string tag)
        {
            Match match = Regex.Match(content,
                "```[\\t ]*" + tag + "[\\t ]*\\r?\\n(?<code>[\\s\\S]*?)```",
                RegexOptions.IgnoreCase);
            if (match.Success)
            {
                return match.Groups["code"].Value.Trim();
            }

            if (tag == "csv")
            {
                // 模型偶尔省略围栏:以表头开头、后面跟着若干行的段落就是变量表
                Match loose = Regex.Match(content,
                    "(?m)^(?<code>(?:变量名|软元件),[^\\r\\n]*(?:\\r?\\n[^\\r\\n]+)+)");
                return loose.Success ? loose.Groups["code"].Value.Trim() : null;
            }

            // 没写 st 标签时,取第一个不是 csv 的代码块
            foreach (Match any in Regex.Matches(content, "```[\\t ]*(?<tag>[A-Za-z]*)\\r?\\n(?<code>[\\s\\S]*?)```"))
            {
                if (!any.Groups["tag"].Value.Equals("csv", StringComparison.OrdinalIgnoreCase))
                {
                    return any.Groups["code"].Value.Trim();
                }
            }

            return null;
        }

        /// <summary>
        /// 把 TIA 的导入/编译报错回喂给模型,让它输出修正后的完整 SCL。返回新文件的路径。
        /// 提示词里强调保持块名不变,避免重试时项目里残留两个块。
        /// </summary>
        public static string RepairScl(string previousScl, string errorText, string outputDir, LlmConfig config)
        {
            Validate(config);

            string request =
                "下面这段 SCL 在 TIA Portal(V15.1~V21)里导入或编译失败了,请修正后重新输出完整代码。\n" +
                "要求:只输出一个 ```scl 代码块,不要任何解释;块名保持不变;" +
                "不要新增对外部 DB、I/O 地址或不存在的块的引用,不确定时用纯逻辑实现。\n\n" +
                "【TIA 报错】\n" + errorText + "\n\n" +
                "【原代码】\n```scl\n" + previousScl + "\n```";

            return WriteScl(CallChatCompletions(config, request), null, outputDir);
        }

        private static string WriteScl(string content, string blockNameOverride, string outputDir)
        {
            string scl = ExtractCode(content);
            if (string.IsNullOrWhiteSpace(scl))
            {
                throw new InvalidOperationException("AI 返回的内容里没有可用的 SCL 代码块。原始返回:\n" + content);
            }

            string blockName = string.IsNullOrWhiteSpace(blockNameOverride) ? DetectBlockName(scl) : blockNameOverride;
            if (string.IsNullOrWhiteSpace(blockName))
            {
                throw new InvalidOperationException("无法从生成的 SCL 中识别块名,请检查 FUNCTION / FUNCTION_BLOCK 声明是否正确。");
            }

            Directory.CreateDirectory(outputDir);
            string filePath = Path.Combine(outputDir, blockName + ".scl");
            // 必须带 UTF-8 BOM:TIA 导入无 BOM 的文件时会按 ANSI 解析中文,导致语法错误
            File.WriteAllText(filePath, scl, new UTF8Encoding(true));
            Console.WriteLine("SCL written to " + filePath);
            Console.WriteLine("----- generated SCL -----");
            Console.WriteLine(scl);
            Console.WriteLine("----- end of SCL -----");
            return filePath;
        }

        /// <summary>
        /// 生成梯形图:让模型只返回一张"梯级 JSON",由界面画出来并转成 SCL。
        /// 支持触点/线圈/串并联、TON/TOF/TP、CTU、比较指令;定时器/计数器会转成 FB。
        /// </summary>
        private const string LadderPrompt =
            "你是西门子 S7-1200 梯形图(LAD)编程老师,给 PLC 初学者做示范。\n" +
            "根据用户需求,只输出一个 JSON 对象,不要输出任何解释、不要 ```json 代码块标记,JSON 之外一个字都不要写。\n" +
            "JSON 结构固定为:\n" +
            "{\"title\":\"电机启停控制\",\"description\":\"按启动按钮运行,按停止按钮停止,运行 3 秒后输出延时到信号\"," +
            "\"explanation\":\"先把起动按钮和电机自己的常开触点并在一条路上,按下起动后即使松开手,电流也能经自己的触点继续走,这就是自锁。\\n" +
            "停止按钮用常闭触点串在后面,不按时它一直通着,一按就断开,整条回路失电,电机停下。\\n" +
            "电机运行后,第二路用它的常开触点给 TON 定时器计时,满 3 秒才把延时到置位,避免刚起动就动作。\\n" +
            "第三路用起动按钮的上升沿给 CTU 计数,停止按钮同时做复位,计到 10 件输出计数到;最后一路拿计数值和 5 比较,到数就报警。\",\n" +
            " \"tags\":[{\"name\":\"启动按钮\",\"address\":\"I0.0\",\"type\":\"Bool\",\"comment\":\"启动按钮(常开)\"}," +
            "{\"name\":\"停止按钮\",\"address\":\"I0.1\",\"type\":\"Bool\",\"comment\":\"停止按钮(常闭)\"}," +
            "{\"name\":\"电机\",\"address\":\"Q0.0\",\"type\":\"Bool\",\"comment\":\"电机运行\"}," +
            "{\"name\":\"延时到\",\"address\":\"Q0.1\",\"type\":\"Bool\",\"comment\":\"延时到\"}," +
            "{\"name\":\"计数当前值\",\"address\":\"MW10\",\"type\":\"Int\",\"comment\":\"计数当前值\"}," +
            "{\"name\":\"计数到\",\"address\":\"Q0.2\",\"type\":\"Bool\",\"comment\":\"计数到\"}," +
            "{\"name\":\"报警\",\"address\":\"Q0.3\",\"type\":\"Bool\",\"comment\":\"报警\"}],\n" +
            " \"rungs\":[" +
            "{\"comment\":\"起保停\",\"out\":\"电机\",\"action\":\"coil\",\"logic\":{\"type\":\"series\",\"items\":[" +
            "{\"type\":\"parallel\",\"items\":[{\"type\":\"contact\",\"tag\":\"启动按钮\",\"nc\":false}," +
            "{\"type\":\"contact\",\"tag\":\"电机\",\"nc\":false}]}," +
            "{\"type\":\"contact\",\"tag\":\"停止按钮\",\"nc\":true}]}}," +
            "{\"comment\":\"运行 3 秒后接通\",\"action\":\"ton\",\"instance\":\"T1\",\"preset\":\"3s\",\"out\":\"延时到\"," +
            "\"logic\":{\"type\":\"contact\",\"tag\":\"电机\",\"nc\":false}}," +
            "{\"comment\":\"按一次计一件,到 10 件接通\",\"action\":\"ctu\",\"instance\":\"C1\",\"preset\":\"10\"," +
            "\"out\":\"计数到\",\"cv\":\"计数当前值\",\"logic\":{\"type\":\"contact\",\"tag\":\"启动按钮\",\"nc\":false}," +
            "\"reset\":{\"type\":\"contact\",\"tag\":\"停止按钮\",\"nc\":false}}," +
            "{\"comment\":\"计数大于等于 5 报警\",\"out\":\"报警\",\"action\":\"coil\",\"logic\":{\"type\":\"compare\"," +
            "\"left\":\"计数当前值\",\"op\":\">=\",\"right\":\"5\"}}]}\n" +
            "硬性要求:\n" +
            "1. logic 的 type 只能是 contact(触点)、series(串联)、parallel(并联)、compare(比较);" +
            "contact 必须带 tag 和 nc(常闭为 true);series/parallel 必须带 items 数组;" +
            "compare 必须带 left、op、right,op 只能是 = <> > < >= <=。\n" +
            "2. 比较的左右操作数只能是 Int/DInt/Real 变量名或数字(如 left:\"Count\", right:\"5\"),不要写字符串。\n" +
            "3. tags 的 type 只能是 Bool、Int、DInt、Real:Bool 用 I/Q/M 加字节.位(如 I0.0、Q0.0、M0.0)," +
            "Int 用 MW(如 MW10)、DInt 用 MD(如 MD12)、Real 用 MD(如 MD20);不要写 DB 地址。\n" +
            "4. 每个 rung 必须有 out、action;除值运算指令外 logic 必须写;action 只能是:" +
            "coil(普通线圈)、set(置位)、reset(复位)、ton(接通延时)、tof(断开延时)、tp(脉冲)、" +
            "tonr(保持型接通延时)、ctu(加计数)、ctd(减计数)、ctud(加减计数)、rtrig(上升沿)、ftrig(下降沿)、" +
            "move(赋值)、add/sub/mul/div(加减乘除)、norm(归一化)、scale(缩放)、limit(限幅)、" +
            "conv(类型转换)、round(四舍五入)、trunc(取整)、shl/shr(左移/右移)、rol/ror(循环左移/右移)、" +
            "and/or/xor/not(字逻辑)。\n" +
            "5. 定时器/计数器/边沿指令必须写 instance(字母开头、唯一,如 T1、C1、E1);out 是输出 Bool 变量名;" +
            "定时器 preset 只写时间常量(如 \"3s\"、\"500ms\");计数器 preset 写整数或 Int 变量名," +
            "可选 cv(把当前值 CV 写到某个 Int 变量,供后面的 compare 使用);" +
            "ctu 可选 reset(复位条件 logic);tonr 需要 reset(复位条件 logic);" +
            "ctd 需要 ld(装载条件 logic)、可选 cv;ctud 需要 cd(减计数条件 logic)、ld(装载条件 logic)、" +
            "reset(复位条件),可选 cv 和 qd(把 QD 写到某个 Bool 变量)。\n" +
            "6. 值运算指令(move/add/sub/mul/div/norm/scale/limit/conv/round/trunc/shl/shr/rol/ror/and/or/xor/not)" +
            "必须写 in1(源值),out 是结果变量;add/sub/mul/div/and/or/xor 还要写 in2;" +
            "norm/scale/limit 要写 min 和 max;conv 要写 type(目标类型只能是 Int/DInt/Real);round/trunc 的 out 请用 DInt 变量;" +
            "norm/scale 的 out 请用 Real 变量;and/or/xor/not 的 out 用 Int 或 DInt 变量;" +
            "shl/shr/rol/ror 的移位数写 preset;这些指令的 logic 可不填,填了只作为 EN 使能条件。" +
            "仍然不要用跳转/标签、块调用(FB/FC)、模拟量 PID、通信指令;" +
            "一个条件驱动多个输出时,拆成多个梯级分别写。\n" +
            "7. 变量名和标签名保持一致;输入用 I 地址,输出用 Q 地址,中间继电器用 M 地址,设定值用 MW。\n" +
            "8. 梯级数量控制在 1~8 个,只实现用户需求里真正需要的逻辑,不要凑数。\n" +
            "9. 输出必须是能被 JSON 解析器直接解析的纯 JSON(中文按 UTF-8,不要转义成 \\uXXXX)。\n" +
            "10. title、description、每个 tag 的 comment、每个 rung 的 comment 一律写简体中文" +
            "(例如\"启动按钮(常开)\"\"电机运行\"\"延时 3 秒后接通\"),禁止用英文写任何注解,也不要中英混写。\n" +
            "11. tags 的 name、rung 的 out、logic 里的 tag 一律写简体中文变量名" +
            "(如\"启动按钮\"\"电机\"\"计数当前值\"),不要用 Start / Stop / Motor 这类英文;" +
            "只有定时器/计数器实例名 instance(如 T1、C1)和地址(I0.0、Q0.0、MW10)保持字母数字不变。" +
            "西门子标准符号(IN/Q/PT/ET/CU/CV/PV 等)照常使用,不要翻译。\n" +
            "12. explanation 是这张图的设计思路解说,给初学者看的,必须写:先用一句话说整体思路," +
            "再逐个梯级说明这一路在做什么、为什么这么接(自锁、互锁、常闭停止、上升沿、定时/计数的作用)," +
            "最后说清输出怎么动作、什么条件下复位。用自然段写,段与段之间用 \\n 分隔,每段 2~3 句," +
            "总量 150~400 字,只讲思路不贴代码,也不要重复 title/description 的原文。";

        /// <summary>界面入口:生成梯形图 JSON。</summary>
        public static string GenerateLadder(string request, LlmConfig config)
        {
            return GenerateLadder(request, config, null);
        }

        /// <summary>带图片附件(照片或 PDF 页)的梯形图生成。</summary>
        public static string GenerateLadder(string request, LlmConfig config, IList<string> images)
        {
            Validate(config);
            return CallChatCompletions(config, LadderPrompt, request, images);
        }

        /// <summary>
        /// 按修改建议调整上一版梯形图 JSON。只改建议涉及的梯级和变量,其余保持原样,
        /// 这样比重新画整张图更省 token,也更符合用户"只改一处"的预期。
        /// </summary>
        public static string ReviseLadder(string previousJson, string originalRequest, string suggestion,
            LlmConfig config)
        {
            Validate(config);

            string body =
                "这次是修改上一版梯形图,不要重新设计整张图。\n" +
                "要求:只改和修改建议相关的梯级或变量,未被提到的梯级、变量名、地址、注释全部原样保留;" +
                "梯级总数按需增减,仍遵守上面的全部硬性要求;输出完整的 JSON,不要只给片段。\n\n" +
                "【原始控制要求】\n" + (string.IsNullOrWhiteSpace(originalRequest) ? "(无)" : originalRequest) + "\n\n" +
                "【修改建议】\n" + suggestion + "\n\n" +
                "【上一版 JSON】\n" + previousJson;

            return CallChatCompletions(config, LadderPrompt, body);
        }

        /// <summary>把 PLC 通用知识库拼在陪学导师的系统提示后面。</summary>
        private static string TutorSystem(string knowledgeContext)
        {
            if (string.IsNullOrWhiteSpace(knowledgeContext))
            {
                return TutorPrompt;
            }

            return TutorPrompt + "\n\n【PLC 通用知识库】\n" + knowledgeContext +
                   "\n回答、出题、批改时优先使用上面知识库的内容;通用原理和行业实践都要覆盖,不要绑定任何特定出版物或章节。";
        }

        /// <summary>逐行讲解一段 SCL,供陪学面板显示。</summary>
        public static string ExplainScl(string scl, LlmConfig config, string knowledgeContext)
        {
            Validate(config);
            string request =
                "请逐行讲解下面这段 SCL。每一行输出一条 `行 N| 作用`,最后用两三句话总结整体思路和容易踩坑的地方。\n\n" +
                "```scl\n" + scl + "\n```";
            return CallChatCompletions(config, TutorSystem(knowledgeContext), request);
        }

        /// <summary>陪学问答:针对当前代码或需求提问,返回导师回答。</summary>
        public static string AskTutor(string question, string currentScl, LlmConfig config, string knowledgeContext)
        {
            Validate(config);
            string request = question;
            if (!string.IsNullOrWhiteSpace(currentScl))
            {
                request += "\n\n【当前编辑器里的代码】\n```scl\n" + currentScl + "\n```";
            }

            return CallChatCompletions(config, TutorSystem(knowledgeContext), request);
        }

        /// <summary>出一练习题:只给需求和提示,不给任何代码。</summary>
        public static string MakeExercise(string topic, LlmConfig config, string knowledgeContext)
        {
            Validate(config);
            string request =
                "请给一位正在学 SCL 的初学者出一道练习题。\n" +
                "要求:写明功能需求(输入/输出变量名和类型)、必须遵守的约束、2~3 条提示;" +
                "**不要给出任何代码**;总长度 200 字以内;标题写「练习:xxx」。\n" +
                (string.IsNullOrWhiteSpace(topic) ? "主题:自锁、互锁、定时器,任选其一。" : "主题:" + topic);
            return CallChatCompletions(config, TutorSystem(knowledgeContext), request);
        }

        /// <summary>批改学员自己写的代码:结论、逐条问题、改进建议、打分。</summary>
        public static string ReviewScl(string exercise, string userScl, LlmConfig config, string knowledgeContext)
        {
            Validate(config);
            string request =
                "请批改下面这位学员自己写的 SCL 代码,按这个结构输出:\n" +
                "1. 结论:通过 / 有错误(一句话说清)\n" +
                "2. 逐条列出问题:`行 N| 问题| 应该怎么写`\n" +
                "3. 可以改进的地方(最多 3 条)\n" +
                "4. 评分 1-10 分 + 一句鼓励\n" +
                "代码正确时也要指出可以更好的地方,不要只夸。\n";

            if (!string.IsNullOrWhiteSpace(exercise))
            {
                request += "\n【题目】\n" + exercise + "\n";
            }

            request += "\n【学员代码】\n```scl\n" + userScl + "\n```";
            return CallChatCompletions(config, TutorSystem(knowledgeContext), request);
        }

        /// <summary>
        /// 按「上线检查」的结果修正代码:让模型只改检查里指出的问题,输出完整 SCL。
        /// 返回的是模型原文(可能带 ```scl 包裹),由调用方取代码块。
        /// </summary>
        public static string FixSclByCheck(string previousScl, string checkReport, LlmConfig config)
        {
            Validate(config);
            string request =
                "下面这段 SCL 在本工具「上线检查」里没通过。请逐条核对检查项," +
                "只修真正有问题的地方,然后输出修正后的完整代码。\n" +
                "硬性要求:只输出一个 ```scl 代码块,块名保持不变,不要新增对外部 DB、I/O 地址或不存在的块的引用;" +
                "不要改变变量名,除非检查项明确指出变量名有误。\n\n" +
                "【上线检查结果】\n" + checkReport + "\n\n" +
                "【原代码】\n```scl\n" + previousScl + "\n```";
            return CallChatCompletions(config, SystemPrompt, request);
        }

        /// <summary>
        /// 编写页的自由对话:system 里带整个工具的真实状态,history 里带最近几轮问答。
        /// history 的 Key 是 "user" / "assistant"。
        /// </summary>
        public static string Chat(string appContext, IList<KeyValuePair<string, string>> history,
            string question, LlmConfig config)
        {
            Validate(config);

            List<Dictionary<string, object>> messages = new List<Dictionary<string, object>>();
            messages.Add(Message("system", AssistantPrompt + "\n\n" + appContext));
            if (history != null)
            {
                foreach (KeyValuePair<string, string> item in history)
                {
                    messages.Add(Message(item.Key, item.Value));
                }
            }

            messages.Add(Message("user", question));
            return SendMessages(config, messages);
        }

        /// <summary>
        /// 「AI 辅助安装」页的一次性问答:environment 是本机检测结果,
        /// 让模型只针对真实缺失项给安装/权限建议。
        /// </summary>
        public static string AskInstaller(string question, string environment, LlmConfig config)
        {
            Validate(config);

            List<Dictionary<string, object>> messages = new List<Dictionary<string, object>>();
            messages.Add(Message("system", InstallerPrompt + "\n\n【本机环境检测】\n" + environment));
            messages.Add(Message("user", question));
            return SendMessages(config, messages);
        }

        private static Dictionary<string, object> Message(string role, string content)
        {
            Dictionary<string, object> message = new Dictionary<string, object>();
            message["role"] = role;
            message["content"] = content;
            return message;
        }

        /// <summary>用户消息:带图片时按 OpenAI 视觉格式把 content 变成 text + image_url 数组。</summary>
        internal static Dictionary<string, object> MessageWithImages(string content, IList<string> imageDataUrls)
        {
            Dictionary<string, object> message = new Dictionary<string, object>();
            message["role"] = "user";
            if (imageDataUrls == null || imageDataUrls.Count == 0)
            {
                message["content"] = content;
                return message;
            }

            List<object> parts = new List<object>();
            Dictionary<string, object> textPart = new Dictionary<string, object>();
            textPart["type"] = "text";
            textPart["text"] = content;
            parts.Add(textPart);

            foreach (string url in imageDataUrls)
            {
                Dictionary<string, object> imagePart = new Dictionary<string, object>();
                imagePart["type"] = "image_url";
                Dictionary<string, object> imageUrl = new Dictionary<string, object>();
                imageUrl["url"] = url;
                imagePart["image_url"] = imageUrl;
                parts.Add(imagePart);
            }

            message["content"] = parts;
            return message;
        }

        /// <summary>从模型回复里取出 SCL 代码块(没有围栏时把整段当代码)。</summary>
        public static string ExtractSclCode(string content)
        {
            return ExtractCode(content);
        }

        /// <summary>用一句极短的请求验证地址 / Key / 模型是否可用。失败时抛出带中文说明的异常。</summary>
        public static void TestConnection(LlmConfig config)
        {
            Validate(config);
            string reply = CallChatCompletions(config, "只回复两个字:可用");
            if (string.IsNullOrWhiteSpace(reply))
            {
                throw new InvalidOperationException("接口有响应,但内容为空,请检查模型名称是否正确。");
            }
        }

        /// <summary>
        /// 带工具(function calling)的一轮对话:模型可以直接要求执行软件里的操作。
        /// 接口不支持 tools 时抛出 LlmToolsUnsupportedException,由调用方退回纯文本 JSON 协议。
        /// </summary>
        public static LlmChatReply ChatWithTools(LlmConfig config, IList<Dictionary<string, object>> messages,
            string toolsJson)
        {
            Validate(config);

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["model"] = string.IsNullOrWhiteSpace(config.Model) ? "deepseek-chat" : config.Model;
            root["temperature"] = 0.2;
            root["messages"] = messages;
            if (!string.IsNullOrWhiteSpace(toolsJson))
            {
                root["tools"] = serializer.DeserializeObject(toolsJson);
                root["tool_choice"] = "auto";
            }

            try
            {
                string json = PostChat(config, serializer.Serialize(root));
                return ParseChatReply(serializer, json);
            }
            catch (InvalidOperationException ex)
            {
                if (IsToolsUnsupported(ex.Message))
                {
                    throw new LlmToolsUnsupportedException(ex.Message, ex);
                }

                throw;
            }
        }

        /// <summary>纯文本模式(带完整对话历史),给不支持 function calling 的接口兜底用。</summary>
        public static string ChatPlainMessages(LlmConfig config, IList<Dictionary<string, object>> messages)
        {
            Validate(config);

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["model"] = string.IsNullOrWhiteSpace(config.Model) ? "deepseek-chat" : config.Model;
            root["temperature"] = 0.2;
            root["messages"] = messages;
            return ExtractAssistantContent(serializer, PostChat(config, serializer.Serialize(root)));
        }

        private static bool IsToolsUnsupported(string message)
        {
            string text = (message ?? string.Empty).ToLowerInvariant();
            bool mentionsTools = text.IndexOf("\"tools\"", StringComparison.Ordinal) >= 0
                || text.IndexOf("tool_calls", StringComparison.Ordinal) >= 0
                || text.IndexOf("function calling", StringComparison.Ordinal) >= 0
                || text.IndexOf("functions", StringComparison.Ordinal) >= 0;
            bool rejected = text.IndexOf("not support", StringComparison.Ordinal) >= 0
                || text.IndexOf("unsupported", StringComparison.Ordinal) >= 0
                || text.IndexOf("unknown", StringComparison.Ordinal) >= 0
                || text.IndexOf("invalid", StringComparison.Ordinal) >= 0
                || text.IndexOf("unrecognized", StringComparison.Ordinal) >= 0
                || text.IndexOf("not allowed", StringComparison.Ordinal) >= 0;
            return mentionsTools && rejected;
        }

        /// <summary>把 {"error":...} 里的信息提炼成一句中文可读的错误。</summary>
        private static string DescribeError(object error)
        {
            if (error is string)
            {
                return (string)error;
            }

            if (error is Dictionary<string, object> map)
            {
                object message;
                if (map.TryGetValue("message", out message) && message != null)
                {
                    return Convert.ToString(message);
                }

                object code;
                if (map.TryGetValue("code", out code) && code != null)
                {
                    return Convert.ToString(code);
                }
            }

            return Convert.ToString(error);
        }

        private static int ReadInt(Dictionary<string, object> map, string key)
        {
            object value;
            if (!map.TryGetValue(key, out value) || value == null)
            {
                return 0;
            }

            int number;
            return int.TryParse(Convert.ToString(value), out number) ? number : 0;
        }

        private static LlmChatReply ParseChatReply(JavaScriptSerializer serializer, string json)
        {
            LlmChatReply reply = new LlmChatReply();

            object parsed = serializer.DeserializeObject(json);
            if (!(parsed is Dictionary<string, object> root))
            {
                reply.Content = json;
                return reply;
            }

            // 有些接口 200 也会返回 {"error":{...}},不能把这种错误 JSON 当正文交给上层
            object error;
            if (root.TryGetValue("error", out error))
            {
                throw new InvalidOperationException("AI 接口返回错误:" + DescribeError(error));
            }

            object choices;
            if (!root.TryGetValue("choices", out choices)
                || !(choices is System.Collections.IList list)
                || list.Count == 0
                || !(list[0] is Dictionary<string, object> first)
                || !first.TryGetValue("message", out choices)
                || !(choices is Dictionary<string, object> message))
            {
                reply.Content = json;
                return reply;
            }

            reply.Message = message;
            object usage;
            if (root.TryGetValue("usage", out usage) && usage is Dictionary<string, object> usageMap)
            {
                reply.PromptTokens = ReadInt(usageMap, "prompt_tokens");
                reply.CompletionTokens = ReadInt(usageMap, "completion_tokens");
                reply.TotalTokens = ReadInt(usageMap, "total_tokens");
            }
            object content;
            if (message.TryGetValue("content", out content) && content is string)
            {
                reply.Content = (string)content;
            }

            object calls;
            if (message.TryGetValue("tool_calls", out calls) && calls is System.Collections.IList callList)
            {
                foreach (object itemObj in callList)
                {
                    if (!(itemObj is Dictionary<string, object> item)
                        || !(item.TryGetValue("function", out calls))
                        || !(calls is Dictionary<string, object> function))
                    {
                        continue;
                    }

                    LlmToolCall call = new LlmToolCall();
                    call.Id = OpennessText(item, "id");
                    if (call.Id.Length == 0)
                    {
                        call.Id = "call_" + (reply.ToolCalls.Count + 1);
                    }
                    call.Name = OpennessText(function, "name");
                    object argumentsObj;
                    if (function.TryGetValue("arguments", out argumentsObj) && argumentsObj != null)
                    {
                        // 多数接口给字符串;少数接口直接给对象,统一转成 JSON 字符串
                        call.Arguments = argumentsObj is string
                            ? (string)argumentsObj
                            : serializer.Serialize(argumentsObj);
                    }

                    reply.ToolCalls.Add(call);
                }
            }
            else if (message.TryGetValue("function_call", out calls) && calls is Dictionary<string, object> legacy)
            {
                // 少数接口用旧的 function_call 字段
                LlmToolCall call = new LlmToolCall
                {
                    Id = "call_legacy",
                    Name = OpennessText(legacy, "name"),
                    Arguments = OpennessText(legacy, "arguments")
                };
                reply.ToolCalls.Add(call);
            }

            return reply;
        }

        private static string OpennessText(Dictionary<string, object> dict, string key)
        {
            object value;
            return dict != null && dict.TryGetValue(key, out value) && value != null ? value.ToString() : string.Empty;
        }

        private static void Validate(LlmConfig config)
        {
            if (config == null || string.IsNullOrWhiteSpace(config.BaseUrl) || string.IsNullOrWhiteSpace(config.ApiKey))
            {
                throw new InvalidOperationException("还没有填写 AI 接口地址和 API Key,请先点右上角\"AI 设置\"。");
            }
        }

        private static string CallChatCompletions(LlmConfig config, string userRequest)
        {
            return CallChatCompletions(config, SystemPrompt, userRequest);
        }

        private static string CallChatCompletions(LlmConfig config, string systemPrompt, string userRequest)
        {
            return CallChatCompletions(config, systemPrompt, userRequest, null);
        }

        /// <summary>images 是 data URL;为空时退回纯文本请求。</summary>
        private static string CallChatCompletions(LlmConfig config, string systemPrompt, string userRequest,
            IList<string> images)
        {
            List<Dictionary<string, object>> messages = new List<Dictionary<string, object>>();
            messages.Add(Message("system", systemPrompt));
            messages.Add(MessageWithImages(userRequest, images));
            return SendMessages(config, messages);
        }

        private static string SendMessages(LlmConfig config, List<Dictionary<string, object>> messages)
        {
            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string model = string.IsNullOrWhiteSpace(config.Model) ? "deepseek-chat" : config.Model;
            string payload = serializer.Serialize(new
            {
                model = model,
                temperature = 0.2,
                messages = messages
            });

            return ExtractAssistantContent(serializer, PostChat(config, payload));
        }

        private static volatile HttpWebRequest ActiveChatRequest;
        private static volatile bool ChatCancelRequested;

        /// <summary>停止当前正在进行的 AI 请求(生成、解释、答疑都会生效)。</summary>
        public static void CancelActiveRequest()
        {
            ChatCancelRequested = true;
            HttpWebRequest active = ActiveChatRequest;
            if (active != null)
            {
                try
                {
                    active.Abort();
                }
                catch (System.Exception)
                {
                    // 已经结束的请求 Abort 失败可以直接忽略
                }
            }
        }

        /// <summary>把 JSON 请求发到 /chat/completions,返回原始响应文本。</summary>
        private static string PostChat(LlmConfig config, string payload)
        {
            ChatCancelRequested = false;
            byte[] body = Encoding.UTF8.GetBytes(payload);

            for (int attempt = 1; ; attempt++)
            {
                HttpWebRequest httpRequest = (HttpWebRequest)WebRequest.Create(config.BaseUrl.TrimEnd('/') + "/chat/completions");
                httpRequest.Method = "POST";
                httpRequest.ContentType = "application/json";
                httpRequest.Headers["Authorization"] = "Bearer " + config.ApiKey;
                // 大段 SCL/梯形图一次生成时 120 秒偏紧,给到 3 分钟
                httpRequest.Timeout = 180000;
                httpRequest.ReadWriteTimeout = 180000;
                httpRequest.ContentLength = body.Length;

                ActiveChatRequest = httpRequest;
                try
                {
                    // GetRequestStream 也要放在 try 里:DNS/端口不可达时它同样会抛 WebException
                    using (Stream stream = httpRequest.GetRequestStream())
                    {
                        stream.Write(body, 0, body.Length);
                    }

                    using (HttpWebResponse response = (HttpWebResponse)httpRequest.GetResponse())
                    using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        return reader.ReadToEnd();
                    }
                }
                catch (WebException ex)
                {
                    // 用户主动停止:转成取消异常,让界面上层走"已停止"分支
                    if (ChatCancelRequested)
                    {
                        throw new System.OperationCanceledException("已停止生成。", ex);
                    }

                    string errorBody = string.Empty;
                    if (ex.Response != null)
                    {
                        using (StreamReader errorReader = new StreamReader(ex.Response.GetResponseStream(), Encoding.UTF8))
                        {
                            errorBody = errorReader.ReadToEnd();
                        }
                    }

                    // 网络抖动(超时/DNS/连接失败)自动重试一次,HTTP 4xx/5xx 不重试
                    bool transient = ex.Status == WebExceptionStatus.Timeout
                                     || ex.Status == WebExceptionStatus.NameResolutionFailure
                                     || ex.Status == WebExceptionStatus.ConnectFailure
                                     || ex.Status == WebExceptionStatus.ConnectionClosed
                                     || ex.Status == WebExceptionStatus.KeepAliveFailure;
                    if (transient && attempt < 2)
                    {
                        System.Threading.Thread.Sleep(600);
                        continue;
                    }

                    throw new InvalidOperationException(
                        "AI 接口请求失败:" + ex.Message + DescribeCommonErrors(errorBody) +
                        (string.IsNullOrWhiteSpace(errorBody) ? string.Empty : Environment.NewLine + errorBody), ex);
                }
                finally
                {
                    if (ActiveChatRequest == httpRequest)
                    {
                        ActiveChatRequest = null;
                    }
                }
            }
        }

        private static string DescribeCommonErrors(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return string.Empty;
            }

            if (body.IndexOf("401", StringComparison.Ordinal) >= 0 ||
                body.IndexOf("invalid_api_key", StringComparison.OrdinalIgnoreCase) >= 0 ||
                body.IndexOf("Unauthorized", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return Environment.NewLine + "提示:API Key 无效或已过期,请重新填写。";
            }

            if (body.IndexOf("404", StringComparison.Ordinal) >= 0)
            {
                return Environment.NewLine + "提示:接口地址可能不对,通常应以 /v1 结尾,例如 https://api.deepseek.com/v1 。";
            }

            if (body.IndexOf("model", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return Environment.NewLine + "提示:模型名称可能不存在,请填写服务商提供的模型名。";
            }

            return string.Empty;
        }

        private static string ExtractAssistantContent(JavaScriptSerializer serializer, string json)
        {
            object parsed = serializer.DeserializeObject(json);
            object choices;
            if (parsed is System.Collections.Generic.Dictionary<string, object> root
                && root.TryGetValue("choices", out choices)
                && choices is System.Collections.IList list
                && list.Count > 0)
            {
                if (list[0] is System.Collections.Generic.Dictionary<string, object> first
                    && first.TryGetValue("message", out choices)
                    && choices is System.Collections.Generic.Dictionary<string, object> message
                    && message.TryGetValue("content", out choices))
                {
                    return choices as string ?? string.Empty;
                }
            }

            return json;
        }

        private static string ExtractCode(string content)
        {
            Match fenced = Regex.Match(content, "```(?:scl|SCL|pascal)?\\s*(?<code>[\\s\\S]*?)```", RegexOptions.Multiline);
            string code = fenced.Success ? fenced.Groups["code"].Value : content;
            return code.Trim();
        }

        public static string DetectBlockName(string scl)
        {
            Match match = Regex.Match(scl, "(?im)^\\s*(?:FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK|DATA_BLOCK)\\s+(?:\"(?<quoted>[^\"]+)\"|(?<plain>[A-Za-z_][A-Za-z0-9_]*))");
            if (!match.Success)
            {
                return null;
            }

            return match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["plain"].Value;
        }
    }
}
