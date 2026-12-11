using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Compilation;
using UnityEngine;

namespace P2PNet.Editor
{
    /// <summary>
    /// 프로젝트에 Facepunch.Steamworks DLL(Facepunch.Steamworks.Win64/Win32/Posix)이 있으면 Standalone 빌드 대상에
    /// P2PNET_FACEPUNCH 심볼을 넣고, 없으면 뺍니다. 이 심볼이 있을 때만 Steam 어댑터(P2PNet.Steam)가 컴파일됩니다.
    ///
    /// - DLL을 지운 뒤 어댑터가 컴파일 오류를 내면 도메인이 다시 로드되지 않으므로, 이미 로드된 이 스크립트가
    ///   프로젝트 변경(<see cref="EditorApplication.projectChanged"/>)을 보고 심볼을 뺍니다.
    /// - 끄려면 Project Settings > Player > Scripting Define Symbols에 P2PNET_NO_AUTO_DEFINE을 넣습니다(그러면 P2PNET_FACEPUNCH를 직접 관리).
    /// </summary>
    [InitializeOnLoad]
    internal static class FacepunchDefine
    {
        internal const string Symbol = "P2PNET_FACEPUNCH";
        internal const string OptOutSymbol = "P2PNET_NO_AUTO_DEFINE";
        private const string AssemblyPrefix = "Facepunch.Steamworks";

        static FacepunchDefine()
        {
            EditorApplication.delayCall += Apply;
            EditorApplication.projectChanged -= Apply;
            EditorApplication.projectChanged += Apply;
        }

        /// <summary>프로젝트에 Facepunch.Steamworks 관리 DLL이 있는지.</summary>
        internal static bool IsInstalled()
        {
            try
            {
                return CompilationPipeline.GetPrecompiledAssemblyPaths(CompilationPipeline.PrecompiledAssemblySources.UserAssembly)
                    .Select(System.IO.Path.GetFileNameWithoutExtension)
                    .Any(name => name != null && name.StartsWith(AssemblyPrefix, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void Apply()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            var target = NamedBuildTarget.Standalone;
            string current = PlayerSettings.GetScriptingDefineSymbols(target);
            var symbols = current.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
            if (symbols.Contains(OptOutSymbol)) return;
            bool installed = IsInstalled();
            bool present = symbols.Contains(Symbol);
            if (installed == present) return;
            if (installed) symbols.Add(Symbol);
            else symbols.RemoveAll(s => s == Symbol);
            PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", symbols));
            Debug.Log(installed
                ? $"[P2PNet] Facepunch.Steamworks found: added {Symbol} to the Standalone scripting defines (Steam mode adapter enabled)"
                : $"[P2PNet] Facepunch.Steamworks not found: removed {Symbol} from the Standalone scripting defines");
        }
    }
}
