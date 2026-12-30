using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CoCoFlow.Core;

// 标准 Provider 扫描项目给定的程序集，把状态、输入与输出登记进目录并为 Host 建立运行时绑定。
namespace CoCoFlow.StateGraph
{
    #region Internal Logic
    /// <summary>为框架提供已冻结的图目录和每个实例的接线。</summary>
    internal interface IHostBindingProvider
    {
        GraphDescriptorCatalog Catalog { get; }

        bool TryConfigure(
            HostBindingBuilder builder,
            out CoCoDiagnostic diagnostic);
    }
    #endregion

    #region Public API
    /// <summary>扫描项目状态与依赖，向图编译器提供目录并向 Host 提供实例工厂。</summary>
    public sealed class HostBindingProvider :
        IHostBindingProvider
    {
        private static readonly StatelessMemoryBinding MemoryBinding =
            new StatelessMemoryBinding();

        private readonly GraphDescriptorCatalog _catalog;
        private readonly Dictionary<IntentId, IStandardIntentRegistration> _intentRegistrations;
        internal IReadOnlyList<System.Reflection.Assembly> Assemblies { get; private set; }
        private readonly Dictionary<StateDescriptorId, Type> _stateTypes;
        private readonly Dictionary<OperationId, HostOperatorDefinition>
            _operationBinders;
        private readonly Dictionary<StateBlockId, HostOperatorDefinition>
            _contextBinders;

        internal static bool IsProjectAssembly(string name) =>
            name != "CoCoFlow.Core" && name != "CoCoFlow.Runtime" && name != "CoCoFlow.Editor" &&
            !name.StartsWith("CoCoFlow.Tests.", StringComparison.Ordinal) &&
            !name.StartsWith("CoCoFlow.Fixtures.", StringComparison.Ordinal) &&
            !name.StartsWith("Unity", StringComparison.Ordinal) &&
            !name.StartsWith("System", StringComparison.Ordinal) &&
            !name.StartsWith("mscorlib", StringComparison.Ordinal) &&
            !name.StartsWith("netstandard", StringComparison.Ordinal) &&
            !name.StartsWith("Mono", StringComparison.Ordinal) &&
            !name.StartsWith("com.unity", StringComparison.Ordinal);

        internal static bool HasStateDeclarations(IEnumerable<Assembly> assemblies) =>
            assemblies.SelectMany(GetLoadableTypes).Any(type => type != null && !type.IsAbstract &&
                typeof(StateLogic).IsAssignableFrom(type) && type.IsDefined(typeof(StateAttribute), false));

        /// <summary>可供各图编译共用的已冻结项目描述目录。</summary>
        public GraphDescriptorCatalog Catalog => _catalog;

        /// <summary>从指定项目类型所在程序集构建标准绑定，以该程序集提供状态和操作声明。</summary>
        /// <typeparam name="TMarker">标记需要扫描的项目程序集的类型。</typeparam>
        /// <returns>从标记类型所属程序集发现并冻结的项目绑定。</returns>
        public static HostBindingProvider BuildForAssemblyOf<TMarker>()
        {
            return Build(new[] { typeof(TMarker).Assembly });
        }

        /// <summary>扫描传入的程序集并构建项目目录及运行时绑定，声明冲突或类型不合约时报告错误。</summary>
        /// <param name="assemblies">从中发现状态逻辑、Intent 与 Operator 声明的程序集。</param>
        /// <returns>从给定程序集发现并冻结的项目绑定。声明非法或冲突时抛出异常。</returns>
        public static HostBindingProvider Build(
            IReadOnlyList<System.Reflection.Assembly> assemblies) => Build(assemblies, null);

        bool IHostBindingProvider.TryConfigure(HostBindingBuilder host,
            out CoCoDiagnostic diagnostic) => TryConfigure(host, out diagnostic);

        private HostBindingProvider(
            GraphDescriptorCatalog catalog,
            Dictionary<StateDescriptorId, Type> stateTypes,
            Dictionary<OperationId, HostOperatorDefinition>
                operationBinders,
            Dictionary<StateBlockId, HostOperatorDefinition>
                contextBinders,
            Dictionary<IntentId, IStandardIntentRegistration> intentRegistrations)
        {
            _catalog = catalog;
            _stateTypes = stateTypes;
            _operationBinders = operationBinders;
            _contextBinders = contextBinders;
            _intentRegistrations = intentRegistrations;
        }

        internal static HostBindingProvider Build(
            IReadOnlyList<System.Reflection.Assembly> assemblies,
            IReadOnlyDictionary<StateDescriptorId, Type> aliases,
            IReadOnlyList<UnityEngine.MonoBehaviour> components = null)
        {
            var builder = new GraphDescriptorCatalogBuilder();
            var operationIdsByType =
                new Dictionary<Type, OperationId>();
            var operatorsBySectionType =
                new Dictionary<Type, List<HostOperatorDefinition>>();
            var operationBinders =
                new Dictionary<OperationId, HostOperatorDefinition>();
            var contextBinders =
                new Dictionary<StateBlockId, HostOperatorDefinition>();

            var moduleAssemblies = assemblies.Append(typeof(HostBindingProvider).Assembly)
                .Distinct().OrderBy(assembly => assembly.FullName, StringComparer.Ordinal).ToArray();

            var intentRegistrations = RegisterIntents(moduleAssemblies, builder);
            var intentsByType = intentRegistrations.Values.ToDictionary(item => item.IntentType);

            foreach (System.Reflection.Assembly assembly in moduleAssemblies)
            {
                foreach (Type type in GetLoadableTypes(assembly))
                {
                    if (type == null || !type.IsClass || !typeof(IOperator).IsAssignableFrom(type))
                    {
                        continue;
                    }

                    foreach (var property in type.GetProperties(BindingFlags.Static | BindingFlags.Public |
                                 BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (!property.IsDefined(typeof(OperatorDefinitionAttribute), false)) continue;
                        if (property.PropertyType != typeof(HostOperatorDefinition) || property.GetMethod == null ||
                            !(property.GetValue(null) is HostOperatorDefinition definition) ||
                            definition.Descriptor.OperatorType != type)
                            throw new InvalidOperationException($"Invalid Operator definition {type.FullName}.{property.Name}.");

                        definition.RegisterCatalog(builder, operationIdsByType);
                        bool bound = components == null || components.Any(c => c != null && c.GetType() == type);
                        foreach (var operation in definition.Operations)
                        {
                            var contract = operation.OperationType;
                            if (!operation.IsValid || operationIdsByType.TryGetValue(contract, out var existing) &&
                                existing != operation.OperationId)
                                throw new InvalidOperationException($"Conflicting Operation {contract}.");
                            if (!operatorsBySectionType.TryGetValue(contract, out var owners))
                            {
                                owners = new List<HostOperatorDefinition>();
                                operatorsBySectionType.Add(contract, owners);
                                operationIdsByType.Add(contract, operation.OperationId);
                                operationBinders.Add(operation.OperationId, definition);
                            }
                            if (bound) owners.Add(definition);
                        }

                        foreach (var block in definition.ContextBlocks)
                        {
                            if (!block.IsValid || contextBinders.ContainsKey(block))
                                throw new InvalidOperationException($"Duplicate or invalid Context block declared by {type.FullName}.");
                            contextBinders.Add(block, definition);
                        }
                    }
                }
            }

            int states = 0;
            var stateTypes = new Dictionary<StateDescriptorId, Type>();
            foreach (System.Reflection.Assembly assembly in assemblies)
            {
                foreach (Type type in GetLoadableTypes(assembly).SelectMany(type => aliases == null ?
                             new[] { type } : aliases.Values.Where(value => value == type)))
                {
                    if (type == null ||
                        !type.IsClass ||
                        type.IsAbstract ||
                        !typeof(StateLogic).IsAssignableFrom(type))
                    {
                        continue;
                    }

                    StateAttribute attribute =
                        (StateAttribute)Attribute.GetCustomAttribute(
                            type,
                            typeof(StateAttribute));
                    if (attribute == null)
                    {
                        continue;
                    }

                    if (!StandardDescriptors.TryCreate(type, attribute.Name,
                            out StateDescriptorId descriptorId))
                    {
                        throw new InvalidOperationException(
                            "Standard descriptor id derivation failed for " +
                            type.FullName);
                    }

                    if (aliases != null)
                        descriptorId = aliases.First(pair => pair.Value == type && !stateTypes.ContainsKey(pair.Key)).Key;
                    var properties = StatePropertyBindings.Properties(type);
                    var requiredIntents = new HashSet<IntentId>();
                    foreach (var property in properties.Where(p => p.IsDefined(typeof(IntentAttribute), false)))
                    {
                        if (!intentsByType.TryGetValue(property.PropertyType, out var registration))
                        {
                            registration = StandardSingleIntent.For(property.PropertyType);
                            if (intentRegistrations.ContainsKey(registration.IntentId))
                                throw new InvalidOperationException("Duplicate Intent id for " + property.PropertyType.FullName + ".");
                            registration.RegisterCatalog(builder);
                            intentRegistrations.Add(registration.IntentId, registration);
                            intentsByType.Add(property.PropertyType, registration);
                        }
                        requiredIntents.Add(registration.IntentId);
                    }
                    IntentId[] consumedIntents = requiredIntents
                        .OrderBy(id => id.High).ThenBy(id => id.Low).ToArray();

                    var stateProvides = new HashSet<OperationId>();
                    var stateContextBlocks = new HashSet<StateBlockId>
                    {
                        StandardGraphState.BlockFor(descriptorId),
                    };
                    foreach (var property in properties.Where(p => p.IsDefined(typeof(OperationAttribute), false)))
                    {
                        if (operationIdsByType.TryGetValue(
                                property.PropertyType,
                                out OperationId providedId) &&
                            operatorsBySectionType.TryGetValue(
                                property.PropertyType,
                                out var owners))
                        {
                            stateProvides.Add(providedId);
                            foreach (var owner in owners) stateContextBlocks.UnionWith(owner.ContextBlocks);
                        }
                        else
                        {
                            throw new InvalidOperationException(
                                "State " + type.Name + " provides Operation " +
                                property.PropertyType.Name +
                                " but no Operator registers it.");
                        }
                    }

                    OperationId[] providedSections =
                        ToSortedArray(stateProvides);
                    StateBlockId[] contextBlocks =
                        ToSortedArray(stateContextBlocks);
                    if (!TryRegisterStandardState(
                            builder,
                            type,
                            descriptorId,
                            consumedIntents,
                            providedSections,
                            contextBlocks))
                    {
                        throw new InvalidOperationException(
                            "Standard catalog state registration failed for " +
                            type.Name);
                    }

                    if (stateTypes.ContainsKey(descriptorId))
                    {
                        throw new InvalidOperationException(
                            "Standard State descriptor ids must be unique: " +
                            type.FullName);
                    }

                    stateTypes.Add(descriptorId, type);
                    states++;
                }
            }

            if (states == 0)
            {
                throw new InvalidOperationException(
                    "HostBindingProvider found no State-attributed " +
                    "state logic classes in the scanned assemblies.");
            }

            if (!builder.TryFreeze(
                    out GraphDescriptorCatalog catalog,
                    out CoCoDiagnostic freezeDiagnostic))
            {
                throw new InvalidOperationException(
                    "Standard catalog freeze failed: " + freezeDiagnostic.Message);
            }

            return new HostBindingProvider(
                catalog,
                stateTypes,
                operationBinders,
                contextBinders, intentRegistrations)
                { Assemblies = assemblies.ToArray() };
        }

        private static Dictionary<IntentId, IStandardIntentRegistration> RegisterIntents(
            IEnumerable<System.Reflection.Assembly> assemblies, GraphDescriptorCatalogBuilder builder)
        {
            var registrations = new Dictionary<IntentId, IStandardIntentRegistration>();
            var payloadTypes = new HashSet<Type>();
            var registrarTypes = new HashSet<Type>();
            void Add(IStandardIntentRegistration registration)
            {
                if (registration == null || !registration.IntentId.IsValid ||
                    registration.IntentType == null || !payloadTypes.Add(registration.IntentType) ||
                    registrations.ContainsKey(registration.IntentId) || !registration.RegisterCatalog(builder))
                    throw new InvalidOperationException("Intent registrations require unique valid types and ids.");
                registrations.Add(registration.IntentId, registration);
            }
            foreach (var assembly in assemblies)
            foreach (var type in GetLoadableTypes(assembly))
            {
                if (type == null || !type.IsClass) continue;
                foreach (IntentRegistrationAttribute attribute in
                         type.GetCustomAttributes(typeof(IntentRegistrationAttribute), false))
                    if (registrarTypes.Add(attribute.RegistrationType))
                        Add(Activator.CreateInstance(attribute.RegistrationType) as IStandardIntentRegistration);
            }
            return registrations;
        }

        internal static HashSet<Type> EventListenerTypes(CompiledStateGraph graph)
        {
            var usedLogic = new HashSet<Type>();
            foreach (var layer in graph.Layers)
            foreach (var state in layer.States)
                usedLogic.Add(state.Descriptor.LogicType);

            var result = new HashSet<Type>();
            foreach (var logic in usedLogic)
            foreach (var contract in logic.GetInterfaces())
                if (contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(ICoCoEventListener<>))
                    result.Add(contract.GetGenericArguments()[0]);
            foreach (var payload in result) CoCoDataValue.For(payload);
            return result;
        }

        internal bool TryConfigure(
            HostBindingBuilder bindingBuilder,
            out CoCoDiagnostic diagnostic)
        {
            if (!TryBindRequiredIntent(bindingBuilder, out diagnostic) ||
                !TryBindRequiredOperations(bindingBuilder, out diagnostic) ||
                !TryBindRequiredContext(bindingBuilder, out diagnostic))
            {
                return false;
            }

            return TryBindStandardFactories(bindingBuilder, out diagnostic);
        }

        private bool TryBindRequiredIntent(
            HostBindingBuilder bindingBuilder, out CoCoDiagnostic diagnostic)
        {
            var requirements = bindingBuilder.Graph.IntentRequirements.Requirements;
            diagnostic = CoCoDiagnostic.None;
            if (requirements.Count == 0) return true;
            var bindings = new IStandardIntentSourceBinding[requirements.Count];
            for (int i = 0; i < requirements.Count; i++)
            {
                var requirement = requirements[i];
                if (!_intentRegistrations.TryGetValue(requirement.IntentId, out var registration) ||
                    registration.IntentType != requirement.ValueType)
                {
                    diagnostic = RegistryError(CoCoDiagnosticCode.MissingIntentReducer,
                        "Compiled Intent has no matching standard registration.");
                    return false;
                }
                if (!registration.TryRegisterHost(bindingBuilder, out bindings[i], out diagnostic)) return false;
            }
            if (!bindingBuilder.TryBeginIntentBindings(out diagnostic)) return false;
            var matched = new int[bindings.Length];
            var sources = bindingBuilder.IntentSourceComponents;
            for (int sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
            {
                int match = -1;
                for (int i = 0; i < bindings.Length; i++)
                {
                    if (!bindings[i].Accepts(sources[sourceIndex])) continue;
                    if (match >= 0)
                    {
                        diagnostic = RegistryError(CoCoDiagnosticCode.ManifestConflict,
                            $"Intent source {sources[sourceIndex].GetType().FullName} matches both " +
                            $"{requirements[match].ValueType.FullName} and {requirements[i].ValueType.FullName}.");
                        return false;
                    }
                    match = i;
                }
                if (match < 0)
                {
                    diagnostic = RegistryError(CoCoDiagnosticCode.ManifestConflict,
                        $"Host Intent source at index {sourceIndex} matches no required payload type.");
                    return false;
                }
                if (++matched[match] > requirements[match].MaxContributions)
                {
                    diagnostic = RegistryError(CoCoDiagnosticCode.ManifestConflict,
                        $"Too many Host sources for Intent {requirements[match].ValueType.FullName}. " +
                        $"The declared source capacity is {requirements[match].MaxContributions}.");
                    return false;
                }
                if (!bindings[match].TryBind(bindingBuilder, sourceIndex, out diagnostic)) return false;
            }
            for (int index = 0; index < matched.Length; index++)
            {
                if (matched[index] != 0) continue;
                diagnostic = RegistryError(CoCoDiagnosticCode.ManifestConflict,
                    $"Host source is missing for Intent {requirements[index].ValueType.FullName}.");
                return false;
            }
            return true;
        }

        private bool TryBindRequiredOperations(
            HostBindingBuilder bindingBuilder,
            out CoCoDiagnostic diagnostic)
        {
            IReadOnlyList<GraphOperationProvision> operations =
                bindingBuilder.Graph.OperationProvides.Provides;
            for (int index = 0; index < operations.Count; index++)
            {
                OperationId operationId = operations[index].OperationId;
                if (!_operationBinders.TryGetValue(
                        operationId,
                        out HostOperatorDefinition registrar))
                {
                    diagnostic = RegistryError(
                        CoCoDiagnosticCode.MissingOperationBinding,
                        "No standard Operator owns compiled Operation Section " +
                        operationId + ".");
                    return false;
                }

                if (!registrar.TryBindOperation(
                        operationId,
                        bindingBuilder,
                        out diagnostic))
                {
                    return false;
                }
            }

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private bool TryBindRequiredContext(
            HostBindingBuilder bindingBuilder,
            out CoCoDiagnostic diagnostic)
        {
            IReadOnlyList<ContextStateBlockRequirement> blocks =
                bindingBuilder.Graph.ContextStateRequirements.Blocks;
            for (int blockIndex = 0; blockIndex < blocks.Count; blockIndex++)
            {
                ContextStateBlockRequirement block = blocks[blockIndex];
                if (TryFindStandardGraphState(
                        bindingBuilder,
                        block.BlockId,
                        out CompiledStateLayer graphLayer,
                        out CompiledState graphState))
                {
                    if (!TryBindStandardGraphBlock(
                            bindingBuilder,
                            block,
                            graphLayer,
                            graphState,
                            out diagnostic))
                    {
                        return false;
                    }

                    continue;
                }

                for (int slotIndex = 0;
                     slotIndex < block.Slots.Count;
                     slotIndex++)
                {
                    ContextStateSlotRequirement slot = block.Slots[slotIndex];
                    if (!_contextBinders.TryGetValue(
                            block.BlockId,
                            out HostOperatorDefinition registrar))
                    {
                        diagnostic = RegistryError(
                            CoCoDiagnosticCode.MissingDescriptor,
                            "No standard Operator owns compiled Context block " +
                            block.BlockId + ".");
                        return false;
                    }

                    if (!registrar.TryBindContextSlot(
                            block.BlockId,
                            slot.SlotId,
                            bindingBuilder,
                            out diagnostic))
                    {
                        return false;
                    }
                }
            }

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private static bool TryFindStandardGraphState(
            HostBindingBuilder bindingBuilder,
            StateBlockId blockId,
            out CompiledStateLayer ownerLayer,
            out CompiledState ownerState)
        {
            for (int layerIndex = 0;
                 layerIndex < bindingBuilder.Graph.Layers.Count;
                 layerIndex++)
            {
                CompiledStateLayer layer =
                    bindingBuilder.Graph.Layers[layerIndex];
                for (int stateIndex = 0;
                     stateIndex < layer.States.Count;
                     stateIndex++)
                {
                    CompiledState state = layer.States[stateIndex];
                    if (StandardGraphState.BlockFor(
                            state.Descriptor.DescriptorId) == blockId)
                    {
                        ownerLayer = layer;
                        ownerState = state;
                        return true;
                    }
                }
            }

            ownerLayer = null;
            ownerState = null;
            return false;
        }

        private static bool TryBindStandardGraphBlock(
            HostBindingBuilder bindingBuilder,
            ContextStateBlockRequirement block,
            CompiledStateLayer layer,
            CompiledState state,
            out CoCoDiagnostic diagnostic)
        {
            if (StateFieldBindings.HasFields(state.Descriptor.LogicType))
            {
                object[] args = { bindingBuilder, layer, state, null };
                bool result = (bool)StateFieldBindings.InvokeFields(nameof(StateFieldBindings.BindFields), state.Descriptor.LogicType, args);
                diagnostic = (CoCoDiagnostic)args[3];
                return result;
            }
            StateSlotId slotId = StandardGraphState.SlotFor(
                state.Descriptor.DescriptorId);
            if (block.Slots.Count != 1 || block.Slots[0].SlotId != slotId)
            {
                diagnostic = RegistryError(
                    CoCoDiagnosticCode.InvalidStateSlot,
                    "Standard graph-state block must contain its one matching State slot.");
                return false;
            }

            ulong initialActivation = StateFieldBindings.InitialActivation(bindingBuilder.Graph, state);
            bool hasInitialActivation = initialActivation != 0;
            bool isOnActivePath = hasInitialActivation && !state.IsAnyState;
            GraphStateRecord<int> defaultRecord;
            if (hasInitialActivation)
            {
                if (!ActivationId.TryCreate(
                        initialActivation,
                        out ActivationId activationId) ||
                    !GraphStateRecord<int>.TryCreate(
                        layer.LayerId,
                        state.StateId,
                        isOnActivePath,
                        activationId,
                        0d,
                        0d,
                        isOnActivePath,
                        StatelessMemory.Fingerprint,
                        0,
                        out defaultRecord))
                {
                    diagnostic = RegistryError(
                        CoCoDiagnosticCode.InvalidStateSlot,
                        "Standard graph-state block could not build its initial-state default record.");
                    return false;
                }
            }
            else if (!GraphStateRecord<int>.TryCreateInactive(
                         layer.LayerId,
                         state.StateId,
                         StatelessMemory.Fingerprint,
                         0,
                         out defaultRecord))
            {
                diagnostic = RegistryError(
                    CoCoDiagnosticCode.InvalidStateSlot,
                    "Standard graph-state block could not build its inactive-state default record.");
                return false;
            }

            return bindingBuilder.TryBindGraphStateSlot<
                StatelessMemory,
                int,
                StatelessMemoryBinding>(
                layer.LayerId,
                state.StateId,
                block.BlockId,
                slotId,
                defaultRecord,
                StatelessMemory.Fingerprint,
                MemoryBinding,
                out diagnostic);
        }

        private static bool TryRegisterStandardState(
            GraphDescriptorCatalogBuilder builder,
            Type type,
            StateDescriptorId descriptorId,
            IntentId[] consumedIntents,
            OperationId[] providedSections,
            StateBlockId[] contextBlocks)
        {
            if (StateFieldBindings.HasFields(type))
                return (bool)StateFieldBindings.InvokeFields(nameof(StateFieldBindings.RegisterFields), type, builder, descriptorId,
                    consumedIntents, providedSections, contextBlocks);
            System.Reflection.MethodInfo helper = typeof(HostBindingProvider)
                .GetMethod(
                    "RegisterStateTyped",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Static)
                ?.MakeGenericMethod(type);
            if (helper == null)
            {
                return false;
            }

            object result = helper.Invoke(
                null,
                new object[]
                {
                    builder,
                    descriptorId,
                    consumedIntents,
                    providedSections,
                    contextBlocks
                });
            return result is true;
        }

        private static bool RegisterStateTyped<TLogic>(
            GraphDescriptorCatalogBuilder builder,
            StateDescriptorId descriptorId,
            IntentId[] consumedIntents,
            OperationId[] providedSections,
            StateBlockId[] contextBlocks)
            where TLogic : StateLogic, new()
        {
            StateBlockId graphBlockId =
                StandardGraphState.BlockFor(descriptorId);
            if (!builder.TryRegisterStateBlock(
                    graphBlockId,
                    StateBlockOwner.Graph,
                    out CoCoDiagnostic blockDiagnostic))
            {
                UnityEngine.Debug.LogError(
                    "[StandardBinding] StateBlock registration failed for " +
                    typeof(TLogic).Name + ": " + blockDiagnostic.Message);
                return false;
            }

            bool ok = builder.TryRegisterState<TLogic, EmptyStateConfig, EmptyConfigSchema, StatelessMemory>(
                descriptorId,
                1U,
                new EmptyStateConfig.Freezer(),
                new StateRuntimeRegistration<TLogic, EmptyConfigSchema, StatelessMemory>(
                    EmptySchemas.State, StateFieldBindings.ProvidesActionProgress(typeof(TLogic))),
                consumedIntents,
                providedSections,
                contextBlocks,
                out CoCoDiagnostic diagnostic);
            if (!ok)
            {
                UnityEngine.Debug.LogError(
                    "[StandardBinding] TryRegisterState<" + typeof(TLogic).Name +
                    "> failed: " + diagnostic.Message);
                return false;
            }

            if (!builder.TryRegisterStateSlot<GraphStateRecord<int>>(
                    graphBlockId,
                    StandardGraphState.SlotFor(descriptorId),
                    ContextProjection.Temporal |
                    ContextProjection.Durable,
                    ContextRestorePolicy.Stored,
                    default(GraphStateRecord<int>),
                    StatelessMemory.Fingerprint,
                    default,
                    null,
                    out CoCoDiagnostic slotDiagnostic))
            {
                UnityEngine.Debug.LogError(
                    "[StandardBinding] StateSlot registration failed for " +
                    typeof(TLogic).Name + ": " + slotDiagnostic.Message);
                return false;
            }

            return true;
        }

        private bool TryBindStandardFactories(
            HostBindingBuilder bindingBuilder,
            out CoCoDiagnostic diagnostic)
        {
            var bound = new HashSet<StateDescriptorId>();
            for (int layerIndex = 0;
                 layerIndex < bindingBuilder.Graph.Layers.Count;
                 layerIndex++)
            {
                CompiledStateLayer layer =
                    bindingBuilder.Graph.Layers[layerIndex];
                for (int stateIndex = 0;
                     stateIndex < layer.States.Count;
                     stateIndex++)
                {
                    StateDescriptorId descriptorId =
                        layer.States[stateIndex].Descriptor.DescriptorId;
                    if (!bound.Add(descriptorId))
                    {
                        continue;
                    }

                    if (!_stateTypes.TryGetValue(
                            descriptorId,
                            out Type logicType) ||
                        !TryCreateStandardFactory(
                            logicType,
                            out IStateRuntimeFactory factory))
                    {
                        diagnostic = RegistryError(
                            CoCoDiagnosticCode.MissingDescriptor,
                            "Standard factory creation failed for descriptor " +
                            descriptorId + ".");
                        return false;
                    }

                    if (!bindingBuilder.TryBindState(
                            descriptorId,
                            factory,
                            out diagnostic))
                    {
                        return false;
                    }
                }
            }

            diagnostic = CoCoDiagnostic.None;
            return true;
        }

        private static bool TryCreateStandardFactory(
            Type logicType,
            out IStateRuntimeFactory factory)
        {

            if (!typeof(IStateUpdate).IsAssignableFrom(logicType))
            {
                throw new ArgumentException(
                    "Standard State generic constraint requires IStateUpdate: " + logicType.FullName,
                    nameof(logicType));
            }

            if (StateFieldBindings.HasFields(logicType))
            {
                factory = (IStateRuntimeFactory)StateFieldBindings.InvokeFields(nameof(StateFieldBindings.FieldFactory), logicType);
                return true;
            }
            factory = (IStateRuntimeFactory)typeof(HostBindingProvider)
                .GetMethod(
                    "CreateFactoryTyped",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Static)
                ?.MakeGenericMethod(logicType)
                ?.Invoke(null, null);
            return factory != null;
        }

        private static StateRuntimeFactory<TLogic, StatelessMemory>
            CreateFactoryTyped<TLogic>()
            where TLogic : StateLogic, IStateUpdate, new()
        {
            return new StateRuntimeFactory<TLogic, StatelessMemory>(
                context => new TLogic(),
                () => new StatelessMemory(),
                (source, destination) => { },
                memory => { },
                memory => StatelessMemory.Fingerprint);
        }

        private static Type[] GetLoadableTypes(
            System.Reflection.Assembly assembly)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (System.Reflection.ReflectionTypeLoadException loaded)
            {
                types = loaded.Types;
            }

            Array.Sort(types, CompareTypes);
            return types;
        }

        private static int CompareTypes(Type left, Type right)
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left == null)
            {
                return 1;
            }

            if (right == null)
            {
                return -1;
            }

            return string.CompareOrdinal(left.FullName, right.FullName);
        }

        private static OperationId[] ToSortedArray(
            HashSet<OperationId> source)
        {
            var values = new OperationId[source.Count];
            source.CopyTo(values);
            Array.Sort(values, CompareOperationIds);
            return values;
        }

        private static StateBlockId[] ToSortedArray(
            HashSet<StateBlockId> source)
        {
            var values = new StateBlockId[source.Count];
            source.CopyTo(values);
            Array.Sort(values, CompareBlockIds);
            return values;
        }

        private static int CompareOperationIds(
            OperationId left,
            OperationId right)
        {
            int high = left.High.CompareTo(right.High);
            return high != 0 ? high : left.Low.CompareTo(right.Low);
        }

        private static int CompareBlockIds(
            StateBlockId left,
            StateBlockId right)
        {
            int high = left.High.CompareTo(right.High);
            return high != 0 ? high : left.Low.CompareTo(right.Low);
        }


        private static CoCoDiagnostic RegistryError(
            CoCoDiagnosticCode code,
            string message)
        {
            return CoCoDiagnostic.Error(
                CoCoDiagnosticDomain.Registry,
                code,
                message);
        }
    }
    #endregion
}
