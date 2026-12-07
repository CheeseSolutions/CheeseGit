using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace CheeseGit.Fixtures;

/// <summary>A file change in a generated commit. <see cref="Content"/> null deletes the path.</summary>
public sealed record FileOp(byte[] Path, byte[]? Content, string Mode = "100644")
{
    public static FileOp Write(string path, string content) => new(Encoding.UTF8.GetBytes(path), Encoding.UTF8.GetBytes(content));

    public static FileOp Write(string path, byte[] content) => new(Encoding.UTF8.GetBytes(path), content);

    public static FileOp Delete(string path) => new(Encoding.UTF8.GetBytes(path), null);
}

/// <summary>
/// Writes a <c>git fast-import</c> stream. History is built this way rather
/// than with porcelain commands because it is deterministic (explicit
/// identities, dates and parents), stores paths as raw bytes, and imports
/// 100k commits in seconds.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "A MemoryStream holds no resource to release.")]
public sealed class FastImportWriter
{
    /// <summary>Commit times start here and advance one minute per commit, so topo and date order agree.</summary>
    public const long BaseTime = 1_600_000_000;

    private readonly MemoryStream _stream = new();
    private int _nextMark = 1;

    public int CommitCount => _nextMark - 1;

    /// <summary>
    /// Adds a commit on <paramref name="refName"/> and returns its mark. The
    /// first parent is explicit, so the ref's previous tip does not matter;
    /// no parents makes a root commit.
    /// </summary>
    public int Commit(string refName, string message, IEnumerable<FileOp> ops, params int[] parents)
    {
        var mark = _nextMark++;
        var time = BaseTime + (mark * 60);
        if (parents.Length == 0) Line($"reset {refName}");
        Line($"commit {refName}");
        Line($"mark :{mark}");
        Line($"author Fixture Author <author@example.com> {time} +0000");
        Line($"committer Fixture Committer <committer@example.com> {time} +0000");
        Data(Encoding.UTF8.GetBytes(message + "\n"));
        if (parents.Length > 0) Line($"from :{parents[0]}");
        foreach (var p in parents.Skip(1)) Line($"merge :{p}");
        foreach (var op in ops)
        {
            if (op.Content is null)
            {
                Write("D ");
                QuotedPath(op.Path);
                Line("");
            }
            else
            {
                Write($"M {op.Mode} inline ");
                QuotedPath(op.Path);
                Line("");
                Data(op.Content);
            }
        }
        Line("");
        return mark;
    }

    /// <summary>Points <paramref name="refName"/> (a branch or a lightweight tag) at a commit.</summary>
    public void Ref(string refName, int mark)
    {
        Line($"reset {refName}");
        Line($"from :{mark}");
        Line("");
    }

    /// <summary>Adds an annotated tag.</summary>
    public void AnnotatedTag(string name, int mark, string message)
    {
        Line($"tag {name}");
        Line($"from :{mark}");
        Line($"tagger Fixture Tagger <tagger@example.com> {BaseTime + (mark * 60)} +0000");
        Data(Encoding.UTF8.GetBytes(message + "\n"));
    }

    public byte[] ToBytes()
    {
        Line("done");
        return _stream.ToArray();
    }

    private void Data(byte[] content)
    {
        Line($"data {content.Length}");
        _stream.Write(content);
        Line("");
    }

    /// <summary>C-style quoting with octal escapes, so any byte (newline, invalid UTF-8) survives.</summary>
    private void QuotedPath(byte[] path)
    {
        _stream.WriteByte((byte)'"');
        foreach (var b in path)
        {
            switch (b)
            {
                case (byte)'"' or (byte)'\\':
                    _stream.WriteByte((byte)'\\');
                    _stream.WriteByte(b);
                    break;
                case < 0x20 or >= 0x7f:
                    Write($"\\{Convert.ToString(b, 8).PadLeft(3, '0')}");
                    break;
                default:
                    _stream.WriteByte(b);
                    break;
            }
        }
        _stream.WriteByte((byte)'"');
    }

    private void Line(string text)
    {
        Write(text);
        _stream.WriteByte((byte)'\n');
    }

    private void Write(string text) => _stream.Write(Encoding.UTF8.GetBytes(text));
}
