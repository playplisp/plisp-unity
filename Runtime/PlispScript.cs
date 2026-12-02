using UnityEngine;

namespace PLisp
{
    /// <summary>One .plisp file: its source and its namespace. Made by the .plisp importer.</summary>
    public class PlispScript : ScriptableObject
    {
        [SerializeField, TextArea(5, 30)] string source = "";
        [SerializeField] string ns = "";

        public string Source => source;
        public string Namespace => ns;

        public static PlispScript Create(string source, string ns)
        {
            var s = CreateInstance<PlispScript>();
            s.source = source;
            s.ns = ns;
            return s;
        }

        /// <summary>The name in the first (ns ...) form, or "" when there is none.</summary>
        public static string ReadNamespace(string src)
        {
            var m = System.Text.RegularExpressions.Regex.Match(src ?? "", @"^\s*\(\s*ns\s+(?:\^\S+\s+)?([^\s()\[\]{}""]+)", System.Text.RegularExpressions.RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value : "";
        }
    }
}
