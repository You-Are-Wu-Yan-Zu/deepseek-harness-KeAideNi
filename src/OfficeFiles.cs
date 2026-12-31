using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Globalization;
namespace AivdDesk;

// Small self-contained Office documents. Calculations are opt-in, local and
// limited to numeric cells already written to this sheet.
internal static class OfficeFiles
{
    static readonly XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
    static readonly XNamespace docRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly XNamespace mime = "http://schemas.openxmlformats.org/package/2006/content-types";
    static readonly XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    static readonly XNamespace s = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    const string content = "application/vnd.openxmlformats-officedocument.";
    static bool IsWord(string name) => name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase);
    public static bool ValidName(string? name) => name is {Length: >= 6 and <= 100} &&
        (IsWord(name) || name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) &&
        DesktopFiles.Valid(name[..^5]+".txt","x");
    public static bool Valid(string? name, string? text)
    {
        if (!ValidName(name) || string.IsNullOrWhiteSpace(text) || text.Length > 32000) return false;
        try { XmlConvert.VerifyXmlChars(text); } catch (XmlException) { return false; }
        if (IsWord(name!)) return true;
        var lines = text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        return lines.Length <= 1000 && lines.All(line => line.Count(ch => ch == '\t') < 64);
    }
    static XElement Link(string role,string target) => new(rel+"Relationships",
        new XElement(rel+"Relationship",new XAttribute("Id","rId1"),new XAttribute("Type",docRel.NamespaceName+"/"+role),new XAttribute("Target",target)));
    static XElement Part(string path,string type) => new(mime+"Override",new XAttribute("PartName","/"+path),new XAttribute("ContentType",content+type+"+xml"));
    static XElement Preserve(XNamespace ns, string text) => new(ns+"t",new XAttribute(XNamespace.Xml+"space","preserve"),text);
    static XElement Document(string text)
    {
        var body = new XElement(w+"body");
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            bool heading = line.StartsWith("# ") || line.StartsWith("## ");
            var run = new XElement(w+"r");
            if (heading) run.Add(new XElement(w+"rPr",new XElement(w+"b"),
                new XElement(w+"color",new XAttribute(w+"val","19436A")),
                new XElement(w+"sz",new XAttribute(w+"val",line.StartsWith("# ") ? "36" : "28"))));
            var sections = (heading ? line[(line.IndexOf(' ')+1)..] : line).Split('\t');
            for (int i=0; i<sections.Length; i++)
            {
                if (i!=0) run.Add(new XElement(w+"tab"));
                run.Add(Preserve(w,sections[i]));
            }
            body.Add(new XElement(w+"p",run));
        }
        return new XElement(w+"document",new XAttribute(XNamespace.Xmlns+"w",w.NamespaceName),body);
    }
    static string Column(int index) => index < 26 ? ((char)('A'+index)).ToString() : Column(index/26-1)+Column(index%26);
    static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    static decimal Calculate(string formula, Dictionary<string,decimal> numbers)
    {
        const string address = @"([A-Z]{1,2}[1-9][0-9]{0,3})";
        static InvalidOperationException Invalid() => new("请使用已写入的数字单元格，如 =B2*C2 或 =SUM(D2:D7)。不支持其他函数、空值、循环引用或除以零。");
        decimal Number(string key) => numbers.TryGetValue(key,out decimal n) ? n : throw Invalid();
        if (formula.Length>40) throw Invalid();
        try
        {
            var pair=Regex.Match(formula,@"\A"+address+@"([+*/-])"+address+@"\z",RegexOptions.CultureInvariant);
            if (pair.Success)
            {
                decimal a=Number(pair.Groups[1].Value), b=Number(pair.Groups[3].Value);
                return pair.Groups[2].Value switch
                {
                    "+" => a+b, "-" => a-b, "*" => a*b, "/" when b!=0 => a/b,
                    _ => throw Invalid()
                };
            }
            var sum=Regex.Match(formula,@"\ASUM\(([A-Z]{1,2})([1-9][0-9]{0,3}):\1([1-9][0-9]{0,3})\)\z");
            if (!sum.Success) throw Invalid();
            int first=int.Parse(sum.Groups[2].Value,Invariant), last=int.Parse(sum.Groups[3].Value,Invariant);
            if (last<first || last>1000) throw Invalid();
            decimal total=0;
            for (int r=first;r<=last;r++) total+=Number(sum.Groups[1].Value+r.ToString(Invariant));
            return total;
        }
        catch (OverflowException) { throw Invalid(); }
    }
    static XElement Sheet(string text,bool calculate,HashSet<string> decimals)
    {
        var data = new XElement(s+"sheetData");
        var numbers = new Dictionary<string,decimal>();
        var widths = new int[64];
        int rows = 0, cols = 0;
        foreach (var line in text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
        {
            var row = new XElement(s+"row",new XAttribute("r",++rows));
            var cells = line.Split('\t');
            cols = Math.Max(cols,cells.Length);
            for (int i=0; i<cells.Length; i++)
            {
                string value = cells[i];
                widths[i] = Math.Max(widths[i],value.Sum(ch => ch > 127 ? 2 : 1));
                string column=Column(i), key=column+rows.ToString(Invariant);
                var cell = new XElement(s+"c",new XAttribute("r",key));
                if (rows==1 && (calculate||decimals.Count!=0)) cell.Add(new XAttribute("s",1));
                else if (decimals.Contains(column)) cell.Add(new XAttribute("s",2));
                if (value.Length <= 15 && Regex.IsMatch(value,@"\A-?(0|[1-9][0-9]*)(\.[0-9]+)?\z"))
                {
                    numbers[key]=decimal.Parse(value,Invariant);
                    cell.Add(new XElement(s+"v",value));
                }
                else if (calculate && value.StartsWith('='))
                {
                    var formula=value[1..].ToUpperInvariant();
                    decimal number=Calculate(formula,numbers);
                    numbers[key]=number;
                    cell.Add(new XElement(s+"f",formula),new XElement(s+"v",number));
                }
                else
                {
                    string escaped = Regex.Replace(value,@"_(?=[xX][0-9a-fA-F]{4}_)","_x005F_");
                    cell.Add(new XAttribute("t","inlineStr"),new XElement(s+"is",Preserve(s,escaped)));
                }
                row.Add(cell);
            }
            data.Add(row);
        }
        var sheet = new XElement(s+"worksheet");
        if (decimals.Except(Enumerable.Range(0,cols).Select(Column)).Any())
            throw new InvalidOperationException("两位小数列超出本表范围。");
        if (rows > 1) sheet.Add(new XElement(s+"sheetViews",new XElement(s+"sheetView",new XAttribute("workbookViewId",0),
            new XElement(s+"pane",new XAttribute("ySplit",1),new XAttribute("topLeftCell","A2"),new XAttribute("activePane","bottomLeft"),new XAttribute("state","frozen")))));
        sheet.Add(new XElement(s+"cols",Enumerable.Range(0,cols).Select(i=>new XElement(s+"col",
            new XAttribute("min",i+1),new XAttribute("max",i+1),new XAttribute("width",Math.Clamp(widths[i]+3,12,60)),new XAttribute("customWidth",1)))));
        sheet.Add(data);
        if (rows>1) sheet.Add(new XElement(s+"autoFilter",new XAttribute("ref","A1:"+Column(cols-1)+rows)));
        return sheet;
    }
    static XElement Styles() => XElement.Parse("""
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
          <fonts count="2">
            <font><sz val="11"/><name val="Calibri"/></font>
            <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font>
          </fonts>
          <fills count="3">
            <fill><patternFill patternType="none"/></fill>
            <fill><patternFill patternType="gray125"/></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FF19436A"/><bgColor indexed="64"/></patternFill></fill>
          </fills>
          <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
          <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
          <cellXfs count="3">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
            <xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/>
            <xf numFmtId="2" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
          </cellXfs>
          <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
        </styleSheet>
        """);
    internal static byte[] Build(string name,string text,string? mode=null,string? decimalColumns=null)
    {
        if (!Valid(name,text)) throw new InvalidOperationException("请检查文档名、文字或表格行列数。");
        bool word = IsWord(name);
        if (mode is not (null or "calculate") || (word && (mode!=null || decimalColumns!=null)) ||
            (decimalColumns!=null && (decimalColumns.Length>191 || !Regex.IsMatch(decimalColumns,@"\A[A-Z]{1,2}(,[A-Z]{1,2})*\z"))))
            throw new InvalidOperationException("计算和小数列只适用于 Excel。列名示例：C,D。");
        var decimals=decimalColumns?.Split(',').ToHashSet() ?? [];
        string main = word ? "word/document.xml" : "xl/workbook.xml";
        var types = new XElement(mime+"Types",
            new XElement(mime+"Default",new XAttribute("Extension","rels"),new XAttribute("ContentType","application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(mime+"Default",new XAttribute("Extension","xml"),new XAttribute("ContentType","application/xml")),
            Part(main,word ? "wordprocessingml.document.main" : "spreadsheetml.sheet.main"));
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream,ZipArchiveMode.Create,true))
        {
            void Add(string path,XElement xml)
            {
                var entry = zip.CreateEntry(path, CompressionLevel.Fastest);
                // Stable bytes allow the host to check the child-created file without parsing external content.
                entry.LastWriteTime = new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero);
                using var file = entry.Open();
                xml.Save(file,SaveOptions.DisableFormatting);
            }
            Add("_rels/.rels",Link("officeDocument",main));
            if (word) Add(main,Document(text));
            else
            {
                types.Add(Part("xl/worksheets/sheet1.xml","spreadsheetml.worksheet"));
                Add(main,new XElement(s+"workbook",new XAttribute(XNamespace.Xmlns+"r",docRel.NamespaceName),
                    new XElement(s+"bookViews",new XElement(s+"workbookView")),
                    new XElement(s+"sheets",new XElement(s+"sheet",new XAttribute("name","数据"),new XAttribute("sheetId",1),new XAttribute(docRel+"id","rId1")))));
                var links=Link("worksheet","worksheets/sheet1.xml");
                if (mode!=null || decimalColumns!=null)
                {
                    links.Add(new XElement(rel+"Relationship",new XAttribute("Id","rId2"),
                        new XAttribute("Type",docRel.NamespaceName+"/styles"),new XAttribute("Target","styles.xml")));
                    types.Add(Part("xl/styles.xml","spreadsheetml.styles"));
                    Add("xl/styles.xml",Styles());
                }
                Add("xl/_rels/workbook.xml.rels",links);
                Add("xl/worksheets/sheet1.xml",Sheet(text,mode=="calculate",decimals));
            }
            Add("[Content_Types].xml",types);
        }
        return stream.ToArray();
    }
}
