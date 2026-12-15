using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace CodexToolsHost.Usage
{
    // The archive reader is optional for plain logs. Reuse the host's embedded
    // framework dependencies without extracting assemblies or session data.
    internal static class CompressedLog
    {
        private static readonly Lazy<Type> Reader = new Lazy<Type>(LoadReader);
        private static readonly Dictionary<string, Assembly> Libraries = new Dictionary<string, Assembly>();

        private static Assembly Load(string resource)
        {
            using (var stream = typeof(CompressedLog).Assembly.GetManifestResourceStream(resource))
            using (var bytes = new MemoryStream())
            {
                if (stream == null) throw new FileNotFoundException();
                stream.CopyTo(bytes);
                return Assembly.Load(bytes.ToArray());
            }
        }

        private static Type LoadReader()
        {
            foreach (string name in new[] { "System.Buffers", "System.Numerics.Vectors", "System.Runtime.CompilerServices.Unsafe",
                "System.Threading.Tasks.Extensions", "System.Memory" })
                Libraries[name] = Load("CodexToolsHost.Dependencies." + name + ".dll");
            Libraries["ZstdSharp"] = Load("CodexToolsHost.Usage.ZstdSharp.dll");
            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs args) {
                Assembly result;
                return Libraries.ContainsValue(args.RequestingAssembly) &&
                    Libraries.TryGetValue(new AssemblyName(args.Name).Name, out result) ? result : null;
            };
            return Libraries["ZstdSharp"].GetType("ZstdSharp.DecompressionStream", true);
        }

        internal static Stream Open(Stream input)
        {
            return (Stream)Activator.CreateInstance(Reader.Value, input, 0, true, true);
        }
    }
}
