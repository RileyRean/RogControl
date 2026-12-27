using System;
using System.Reflection;
using System.Runtime.Loader;
using Xunit;

namespace RogControl.Tests
{
    // Runs code as a newly started RogControl: static classes such as TuningGuard read their files once per process, so the code
    // runs in a second copy of this assembly whose static fields are all new. Two calls with the same folder are two starts.
    static class FreshStart
    {
        // start gets the data folder. It must not use variables from outside: the copy cannot see them.
        public static void Run(string dir, Action<string> start)
        {
            Assert.True(start.Target == null || start.Target.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length == 0, "the code uses variables from outside");
            var copy = new AssemblyLoadContext("start", false).LoadFromAssemblyPath(typeof(FreshStart).Assembly.Location);
            Assert.NotSame(typeof(FreshStart).Assembly, copy);
            copy.GetType("RogControl.Services.Log", true).GetProperty("Dir").SetValue(null, dir);
            var method = (MethodInfo)copy.ManifestModule.ResolveMethod(start.Method.MetadataToken);
            object target = method.IsStatic ? null : Activator.CreateInstance(method.DeclaringType, true);
            method.Invoke(target, BindingFlags.DoNotWrapExceptions, null, new object[] { dir }, null);
        }
    }
}
