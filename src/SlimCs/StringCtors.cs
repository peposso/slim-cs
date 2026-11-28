namespace SlimCs
{
    /// <summary>
    /// `new string(...)` in scripts: IL2CPP cannot run string constructors through reflection or method pointers (they are
    /// redirected to String.CreateString at compile time), so scripts call these instead.
    /// </summary>
    public static class StringCtors
    {
        public static string Create(char[] value) => new string(value);
        public static string Create(char c, int count) => new string(c, count);
        public static string Create(char[] value, int startIndex, int length) => new string(value, startIndex, length);
    }
}
