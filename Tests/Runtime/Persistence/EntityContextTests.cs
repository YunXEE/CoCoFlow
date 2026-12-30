using System.Reflection;
using CoCoFlow.StateGraph;
using CoCoFlow.Persistence;
using NUnit.Framework;
using UnityEngine;

namespace CoCoFlow.Tests.Runtime.Persistence
{
    public sealed class EntityContextTests
    {
        [Test]
        public void RetiredEntityTypesAreAbsent()
        {
            var assembly = typeof(StateGraphHost).Assembly;
            foreach (var name in new[] { "EntityContext", "EntityIdentity", "LifecycleContext", "EntityLifecycleState" })
                Assert.IsNull(assembly.GetType("CoCoFlow.StateGraph." + name));
            Assert.IsNull(assembly.GetType("CoCoFlow.Runtime.StateGraph.EntityContext"));
            Assert.IsNull(assembly.GetType("CoCoFlow.Runtime.StateGraph.EntityIdentity"));
            Assert.IsNull(assembly.GetType("CoCoFlow.Runtime.StateGraph.LifecycleContext"));
            Assert.IsNull(assembly.GetType("CoCoFlow.Runtime.StateGraph.EntityLifecycleState"));
        }

        [Test]
        public void PersistenceUniqueIdMapsToStableEntityIdWithoutOwningRuntimeId()
        {
            var root = new GameObject("Persistence Identity Test");
            try
            {
                var persistenceContext = root.AddComponent<PersistenceContext>();
                SetPrivateField(persistenceContext, "stableEntityId", "scene.item.001");

                Assert.AreEqual("scene.item.001", persistenceContext.StableEntityId);

            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            var field = target.GetType().GetField(
                fieldName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Field {fieldName} was not found on {target.GetType().Name}.");
            field.SetValue(target, value);
        }
    }
}
