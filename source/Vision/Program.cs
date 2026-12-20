using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace CosmicOrbit.Vision
{
    internal static class Program
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 12 };
        private static void Send(object value) { Console.WriteLine(Json.Serialize(value)); Console.Out.Flush(); }
        private static string Argument(string[] args, string key) { int i = Array.IndexOf(args, key); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        private static string Value(Dictionary<string, object> request, string name)
        {
            object value; if (!request.TryGetValue(name, out value) || value == null) return null;
            string text = value as string; if (text == null) throw new ArgumentException(name + " must be a string."); return text;
        }
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                string model = Argument(args, "--model");
                var load = Stopwatch.StartNew();
                using (var detector = new LocalFailureDetector(model))
                {
                    string image = Argument(args, "--analyze");
                    if (image != null) { Send(detector.Analyze(image, null)); return 0; }
                    if (!args.Contains("--serve") && !args.Contains("--info")) throw new ArgumentException("Use --model <verified.onnx> with --serve, --info, or --analyze <local.jpg>.");
                    Send(new { ready = true, localOnly = true, failureClass = "failure", modelSha256 = LocalFailureDetector.ModelSha256, modelBytes = LocalFailureDetector.ModelBytes, inputName = "input", inputShape = new[] { 1, 3, 416, 416 }, loadMs = load.ElapsedMilliseconds, runtime = "ONNX Runtime CPU 1.20.1" });
                    if (args.Contains("--info")) return 0;
                    string line;
                    while ((line = Console.ReadLine()) != null)
                    {
                        if (String.IsNullOrWhiteSpace(line)) continue;
                        string id = null;
                        try
                        {
                            if (line.Length > 65536) throw new ArgumentException("The image request is too large.");
                            var request = Json.Deserialize<Dictionary<string, object>>(line);
                            if (request == null) throw new ArgumentException("An image request is required.");
                            id = Value(request, "id"); if (id != null && id.Length > 128) throw new ArgumentException("The request id is too long.");
                            if (String.Equals(Value(request, "operation"), "shutdown", StringComparison.OrdinalIgnoreCase)) { Send(new { id = id, stopped = true }); return 0; }
                            Send(detector.Analyze(Value(request, "imagePath"), id));
                        }
                        catch (Exception ex) { Send(new { id = id, ok = false, error = ex.Message }); }
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Send(new { ready = false, ok = false, error = ex.Message });
                Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 2;
            }
        }
    }
}
