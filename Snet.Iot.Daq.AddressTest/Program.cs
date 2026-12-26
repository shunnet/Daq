using Snet.Model.data;
using Snet.Model.@enum;
using Snet.Utility;

// 每个文件描述独立的 400 字节数据块，文件名和点位地址沿用现有示例。
WriteBlock("short", "DBW", 0, 2, DataType.Int16);
WriteBlock("int", "DBD", 400, 4, DataType.Int);
WriteBlock("int", "DBD", 800, 4, DataType.Int);
WriteBlock("float", "DBD", 1200, 4, DataType.Float);

// 生成一个 S7 组包配置。PLC 地址使用绝对位置，解包偏移从本块的零字节开始。
static void WriteBlock(string name, string area, int start, ushort width, DataType type)
{
    const int blockSize = 400;
    int end = start + blockSize - width;
    string description = $"{start}-{end}数据";
    var points = new List<BytesModel>(blockSize / width);
    for (int offset = 0; offset < blockSize; offset += width)
    {
        points.Add(new BytesModel($"DB5.{area}{start + offset}", description, offset, width, type, dataFormat: DataFormat.ABCD));
    }
    File.WriteAllText($"S7-{name}-{start}~{end}.json", points.ToJson(true));
}
