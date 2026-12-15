using System;
using System.IO;
using System.Linq;
using RevitMCP.Core;

internal static class Program
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static void Main()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string FileAt(string folder, string content)
            {
                string dir = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
                string path = Path.Combine(dir, "texture.jpg");
                File.WriteAllText(path, content);
                return path;
            }
            foreach (string name in new[] {"unifiedbitmap_Bitmap", "bumpmap_Bitmap", " BUMPMAP_BITMAP "})
                Check(MaterialImageMatcher.IsBitmap(name), name);
            foreach (string name in new[] {"thumbnail", "bumpmap_Bitmap_urn", "", null})
                Check(!MaterialImageMatcher.IsBitmap(name), name);
            var a = MaterialImageMatcher.MaterialFolder("Finish:Red", 101);
            var b = MaterialImageMatcher.MaterialFolder("Other", 102);
            foreach (string name in new[] {"Finish:Red", "finish_red", "Finish_Red [101]", "Finish_Red [101-2]"})
                Check(a.IsMatch(name), name);
            Check(!a.IsMatch("Finish_Red [102]"), "wrong id");
            Check(MaterialImageMatcher.MaterialFolder("CON.txt", 1).IsMatch("_CON.txt"), "reserved");
            Check(MaterialImageMatcher.MaterialFolder("", 3).IsMatch("Material_3"), "empty name");

            string first = FileAt(@"Finish_Red [101-2]\maps\a", "same");
            string second = FileAt(@"Finish_Red [101-2]\maps\b", "same");
            string other = FileAt("Other", "different");
            var matcher = new MaterialImageMatcher(root);
            var local = matcher.Resolve(new[] { other, first }, new[] { a });
            Check(local.MatchScope == "material_folder" && local.Candidates.Single() == first, "nested priority");
            Check(!local.IdenticalDuplicates, "single candidate");
            var global = matcher.Resolve(new[] { first }, new[] { b });
            Check(global.MatchScope == "global_filename" && global.Candidates.Single() == first, "fallback");
            var shared = matcher.Resolve(new[] { first, other }, new[] { a, b });
            Check(shared.ConflictReason == "different_content" && shared.Candidates.Length == 2, "shared asset");
            var duplicates = matcher.Resolve(new[] { second, other, first }, new[] { a });
            Check(duplicates.IdenticalDuplicates && duplicates.Candidates.First() == first, "stable local duplicates");
            Check(matcher.Resolve(new[] { first, second }, new[] { b }).IdenticalDuplicates, "global duplicates");
            Check(matcher.Resolve(new[] { first }, new[] { MaterialImageMatcher.MaterialFolder(Path.GetFileName(root), 9) }).MatchScope == "material_folder", "root match");
            File.Delete(first);
            Check(matcher.Resolve(new[] { first, second }, new[] { a }).IdenticalDuplicates, "per-call cache");
            var failed = new MaterialImageMatcher(root).Resolve(new[] { first, second }, new[] { a });
            Check(failed.ConflictReason == "hash_read_failure" && failed.HashErrors.ContainsKey(first), "read failure");
            Console.WriteLine("Material image matching checks passed.");
        }
        finally { Directory.Delete(root, true); }
    }
}
