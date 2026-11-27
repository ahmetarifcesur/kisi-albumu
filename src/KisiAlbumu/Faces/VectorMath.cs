namespace KisiAlbumu.Faces;

public static class VectorMath
{
    public static float[] Normalize(float[] v)
    {
        double sum = 0;
        foreach (var x in v) sum += x * x;
        var len = (float)Math.Sqrt(sum);
        if (len < 1e-12f) return v;
        for (int i = 0; i < v.Length; i++) v[i] /= len;
        return v;
    }

    /// <summary>İki birim vektörün kosinüs benzerliği (1 = aynı, 0 = ilgisiz).</summary>
    public static float Dot(float[] a, float[] b)
    {
        float s = 0;
        for (int i = 0; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    public static void AddTo(float[] acc, float[] v)
    {
        for (int i = 0; i < acc.Length; i++) acc[i] += v[i];
    }
}
