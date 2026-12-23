using System.Text;

namespace Thrud.Runtime;

/// <summary>What <c>typeof</c> and the members of <c>Type</c> call; <see cref="Reflection"/> does the work.</summary>
public static unsafe partial class Intrinsics
{
    private static Status TypeNamed(ExecState* s, ulong* w)
    {
        if (w[0] == 0)
        {
            return Status.NullReference;
        }

        ReadOnlySpan<byte> name = Strings.Bytes(w[0]);
        Charge(s, name.Length);
        return s->Host.Instance.Reflection.Named(Encoding.UTF8.GetString(name), w);
    }

    private static Status TypeOfObject(ExecState* s, ulong* w) =>
        w[0] == 0 ? Status.NullReference : s->Host.Instance.Reflection.OfObject((ObjectHeader*)w[0], w);

    private static Status TypeMembers(ExecState* s, ulong* w)
    {
        ulong found = 0;
        Status status = s->Host.Instance.Reflection.Members(w[0], (int)w[1], w[2], &found);
        w[0] = found;
        return status;
    }

    private static Status TypeIsSubtypeOf(ExecState* s, ulong* w)
    {
        bool isSubtype = false;
        Status status = s->Host.Instance.Reflection.IsSubtype(w[0], w[1], &isSubtype);
        Return(w, isSubtype);
        return status;
    }

    private static Status FieldRead(ExecState* s, ulong* w)
    {
        ulong value = 0;
        Status status = s->Host.Instance.Reflection.Read(w[0], w[1], &value);
        w[0] = value;
        return status;
    }

    private static Status AttributeFind(ExecState* s, ulong* w) => w[1] == 0 ? Status.NullReference : AttributeOf(s, w, w[1], -1);

    private static Status AttributeAt(ExecState* s, ulong* w) => AttributeOf(s, w, 0, (int)w[1]);

    private static Status AttributeOf(ExecState* s, ulong* w, ulong type, int index)
    {
        Status status = s->Host.Instance.Reflection.Attribute(w[0], type, index, out RuntimeFunction* function, out _);
        w[0] = (ulong)function;
        return status;
    }

    private static Status AttributeCount(ExecState* s, ulong* w)
    {
        Status status = s->Host.Instance.Reflection.Attribute(w[0], 0, -1, out _, out int count);
        return status == Status.Ok ? Return(w, count) : status;
    }
}
