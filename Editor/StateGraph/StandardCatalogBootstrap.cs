#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using CoCoFlow.StateGraph;
using UnityEditor;
using UnityEngine;

namespace CoCoFlow.Editor.StateGraph
{
    /// <summary>
    /// Feeds the graph authoring window's descriptor lists from the standard
    /// catalog. Rebuilds on domain reload and on demand via Rescan().
    /// </summary>
    [InitializeOnLoad]
    internal static class StandardCatalogBootstrap
    {
        private static HostBindingProvider _provider;

        static StandardCatalogBootstrap()
        {
            Rescan();
        }

        internal static void Rescan()
        {
            try
            {
                var assemblies = new List<Assembly>();
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string name = assembly.GetName().Name ?? string.Empty;
                    if (HostBindingProvider.IsProjectAssembly(name))
                        assemblies.Add(assembly);
                }

                _provider = HostBindingProvider.Build(assemblies);
            }
            catch (InvalidOperationException)
            {
                _provider = null; // no State classes in this project
            }

            StateGraphEditorCatalogProvider.Provider =
                _provider != null ? (Func<GraphDescriptorCatalog>)(() => _provider.Catalog) : null;
        }

        [MenuItem("CoCoFlow/Setup/Rescan Standard States")]
        internal static void RescanMenu()
        {
            Rescan();
            Debug.Log(
                _provider != null
                    ? "[CoCoFlow] standard catalog refreshed."
                    : "[CoCoFlow] no State-attributed classes found.");
        }
    }
}
#endif
