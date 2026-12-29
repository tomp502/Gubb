using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace Gubb.Compilation;

/// <summary>Describes a compiler-specific authored name for a reusable component.</summary>
/// <param name="Compiler">The compiler identifier such as <c>html</c> or <c>xaml</c>.</param>
/// <param name="Name">The authored element name used by that compiler.</param>
public sealed record ComponentMarkupName(string Compiler, string Name);

/// <summary>Overrides or adds one compiler-specific name for a component key in an application.</summary>
/// <param name="Key">The component's namespaced key.</param>
/// <param name="Compiler">The compiler whose authored name is changed.</param>
/// <param name="Name">The authored element name to use.</param>
public sealed record ComponentMarkupAlias(string Key, string Compiler, string Name);

/// <summary>Describes one public property declared for compiled binding.</summary>
/// <param name="Name">The C# property name or its lowercase hyphenated authored spelling.</param>
/// <param name="PropertyDescriptorName">The public target descriptor used for two-way binding, or null when the property is one-way only.</param>
public sealed record GubbBindableProperty(string Name, string? PropertyDescriptorName);

/// <summary>Contains metadata read from one component type without loading its assembly.</summary>
/// <param name="Key">The namespaced component key used in compiled forms.</param>
/// <param name="AssemblyName">The referenced assembly name used to check the declaration against the application.</param>
/// <param name="TypeName">The fully qualified public component type name.</param>
/// <param name="MarkupNames">Compiler-specific authored names for this component.</param>
/// <param name="Properties">Public properties available to compiled binding.</param>
/// <param name="ShortNameOverrides">Compiler identifiers for which the final key segment is not accepted as an implicit short name.</param>
public sealed record GubbComponentDeclaration(string Key, string AssemblyName, string TypeName,
    IReadOnlyList<ComponentMarkupName> MarkupNames, IReadOnlyList<GubbBindableProperty> Properties,
    IReadOnlyList<string>? ShortNameOverrides = null);

/// <summary>Provides the bounded component metadata shared by form compiler processes.</summary>
public sealed class GubbComponentDeclarations
{
    private const int MaximumComponents = 4096;
    private const int MaximumJsonBytes = 4 * 1024 * 1024;

    /// <summary>Creates a catalogue from component declarations read from referenced assemblies.</summary>
    /// <param name="components">The declarations to copy. Component keys must be unique.</param>
    /// <exception cref="ArgumentNullException"><paramref name="components"/> is null.</exception>
    /// <exception cref="ArgumentException">A declaration is null, invalid, duplicated, or exceeds the metadata limits.</exception>
    public GubbComponentDeclarations(IEnumerable<GubbComponentDeclaration> components)
    {
        ArgumentNullException.ThrowIfNull(components);
        GubbComponentDeclaration?[] supplied = components.Cast<GubbComponentDeclaration?>().ToArray();
        if (supplied.Length > MaximumComponents) throw new ArgumentException("Component declaration count exceeds 4,096.", nameof(components));
        foreach (GubbComponentDeclaration? component in supplied)
        {
            if (component is null) throw new ArgumentException("A component declaration cannot be null.", nameof(components));
            if (!CompiledComponentRegistration.IsValidKey(component.Key) ||
                string.IsNullOrWhiteSpace(component.AssemblyName) || component.AssemblyName.Length > 512 ||
                string.IsNullOrWhiteSpace(component.TypeName) || component.TypeName.Length > 1024 ||
                !Gubb.Html.HtmlBindingPlan.IsQualifiedType(component.TypeName))
                throw new ArgumentException("Every component declaration must have a valid key, assembly, qualified type and declaration collections.", nameof(components));
            if (component.MarkupNames is null || component.Properties is null)
                throw new ArgumentException($"Component declaration '{component.Key}' has missing declaration collections.", nameof(components));
            if (component.MarkupNames.Count > 64 || component.Properties.Count > 512 ||
                component.ShortNameOverrides is { Count: > 16 })
                throw new ArgumentException($"Component declaration '{component.Key}' exceeds its metadata limits.", nameof(components));
            if (component.MarkupNames.Any(markup => markup is null || string.IsNullOrWhiteSpace(markup.Compiler) ||
                    markup.Compiler.Length > 128 || markup.Name.Length > 256 ||
                    string.IsNullOrWhiteSpace(markup.Name) || markup.Compiler.Any(char.IsWhiteSpace) || markup.Name.Any(char.IsWhiteSpace)) ||
                component.Properties.Any(property => property is null || !Gubb.Html.HtmlBindingPlan.IsIdentifier(property.Name) ||
                    property.Name.Length > 256 || property.PropertyDescriptorName is not null &&
                    (property.PropertyDescriptorName.Length > 256 || !Gubb.Html.HtmlBindingPlan.IsIdentifier(property.PropertyDescriptorName))) ||
                component.ShortNameOverrides is not null && component.ShortNameOverrides.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 128))
                throw new ArgumentException($"Component declaration '{component.Key}' has an invalid markup name, property or descriptor member.", nameof(components));
            ComponentMarkupName? stockCollision = component.MarkupNames.FirstOrDefault(markup =>
                StringComparer.Ordinal.Equals(markup.Compiler, "html") &&
                markup.Name.StartsWith("gubb-", StringComparison.OrdinalIgnoreCase));
            if (stockCollision is not null)
                throw new ArgumentException($"Component declaration '{component.Key}' uses reserved HTML stock control name '{stockCollision.Name}'. Choose a name outside gubb-, such as example-rating.", nameof(components));
        }
        GubbComponentDeclaration[] copy = supplied.Select(component => component! with
        {
            MarkupNames = Array.AsReadOnly(component!.MarkupNames.ToArray()),
            Properties = Array.AsReadOnly(component.Properties.ToArray()),
            ShortNameOverrides = Array.AsReadOnly((component.ShortNameOverrides ?? []).ToArray())
        }).ToArray();
        string? duplicateKey = copy.GroupBy(component => component.Key, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).FirstOrDefault();
        if (duplicateKey is not null) throw new ArgumentException($"Component declaration key '{duplicateKey}' is declared more than once.", nameof(components));
        Components = Array.AsReadOnly(copy);
    }

    /// <summary>Gets the copied component declarations.</summary>
    public IReadOnlyList<GubbComponentDeclaration> Components { get; }

    /// <summary>Resolves a compiled binding name to one declared component property and checks its requested direction.</summary>
    /// <param name="component">The declaration whose properties are available to binding.</param>
    /// <param name="bindingName">The C# or lowercase hyphenated property name used by the form compiler.</param>
    /// <param name="requestedMode">The requested <c>one-way</c> or <c>two-way</c> mode, or null to use the property descriptor default.</param>
    /// <param name="property">The matching property when resolution succeeds.</param>
    /// <param name="mode">The resolved binding mode.</param>
    /// <param name="error">A diagnostic when the name is unknown, ambiguous, or the direction is unsupported.</param>
    /// <returns>True when one property and a supported direction were resolved.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="component"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="bindingName"/> is null or empty.</exception>
    public static bool TryResolveBinding(GubbComponentDeclaration component, string bindingName, string? requestedMode,
        out GubbBindableProperty? property, out string mode, out string? error)
        => TryResolveBinding(component, bindingName, requestedMode, out property, out mode, out error, out _);

    internal static bool TryResolveBinding(GubbComponentDeclaration component, string bindingName, string? requestedMode,
        out GubbBindableProperty? property, out string mode, out string? error, out bool declared)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentException.ThrowIfNullOrEmpty(bindingName);
        GubbBindableProperty[] matches = component.Properties.Where(candidate =>
            StringComparer.OrdinalIgnoreCase.Equals(candidate.Name, bindingName) ||
            StringComparer.Ordinal.Equals(ComponentBindingSpelling.ToBindingName(candidate.Name), bindingName) ||
            candidate.Name == "IsEnabled" && bindingName is ("enabled" or "Enabled")).ToArray();
        property = null;
        mode = "one-way";
        declared = matches.Length != 0;
        if (matches.Length == 0)
        {
            error = $"Component '{component.Key}' does not declare bindable property '{bindingName}'.";
            return false;
        }
        if (matches.Length > 1)
        {
            error = $"Component binding name '{bindingName}' matches multiple properties: {string.Join(", ", matches.Select(match => match.Name))}.";
            return false;
        }
        property = matches[0];
        mode = requestedMode ?? (property.PropertyDescriptorName is null ? "one-way" : "two-way");
        if (mode is not ("one-way" or "two-way"))
        {
            error = "Binding mode must be one-way or two-way.";
            return false;
        }
        if (mode == "two-way" && property.PropertyDescriptorName is null)
        {
            error = $"Component property '{property.Name}' has no two-way binding descriptor.";
            return false;
        }
        error = null;
        return true;
    }

    /// <summary>Applies application aliases before the catalogue is passed to form compilers.</summary>
    /// <remarks>An alias replaces the existing authored name for the same compiler. It also disables implicit short-key resolution for that compiler.</remarks>
    /// <param name="aliases">The aliases to apply. Each component/compiler pair can appear once.</param>
    /// <returns>A new catalogue with the aliases applied. This instance is unchanged.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="aliases"/> is null.</exception>
    /// <exception cref="ArgumentException">An alias is null, duplicated, invalid, or names an unknown component key.</exception>
    public GubbComponentDeclarations ApplyAliases(IEnumerable<ComponentMarkupAlias> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        ComponentMarkupAlias[] copy = aliases.ToArray();
        if (copy.Any(alias => alias is null)) throw new ArgumentException("A component alias cannot be null.", nameof(aliases));
        var duplicateAlias = copy.GroupBy(alias => (alias.Key, alias.Compiler))
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateAlias is not null)
            throw new ArgumentException($"Component key '{duplicateAlias.Key.Key}' has more than one {duplicateAlias.Key.Compiler} alias.", nameof(aliases));
        var updated = Components.ToDictionary(component => component.Key, StringComparer.Ordinal);
        foreach (ComponentMarkupAlias alias in copy)
        {
            if (!updated.TryGetValue(alias.Key, out GubbComponentDeclaration? component))
                throw new ArgumentException($"Component alias '{alias.Name}' refers to unknown key '{alias.Key}'.", nameof(aliases));
            if (string.IsNullOrWhiteSpace(alias.Compiler) || string.IsNullOrWhiteSpace(alias.Name) ||
                alias.Compiler.Any(char.IsWhiteSpace) || alias.Name.Any(char.IsWhiteSpace))
                throw new ArgumentException($"Component alias for '{alias.Key}' has an invalid compiler or markup name.", nameof(aliases));
            ComponentMarkupName[] names = component.MarkupNames.Where(markup =>
                !StringComparer.Ordinal.Equals(markup.Compiler, alias.Compiler)).Append(
                new ComponentMarkupName(alias.Compiler, alias.Name)).ToArray();
            string[] overridden = (component.ShortNameOverrides ?? []).Append(alias.Compiler)
                .Distinct(StringComparer.Ordinal).ToArray();
            updated[alias.Key] = component with { MarkupNames = Array.AsReadOnly(names),
                ShortNameOverrides = Array.AsReadOnly(overridden) };
        }
        return new GubbComponentDeclarations(Components.Select(component => updated[component.Key]));
    }

    /// <summary>Reads component declarations from resolved reference assemblies without loading their code.</summary>
    /// <param name="assemblyPaths">The assembly paths to inspect. Missing files are skipped.</param>
    /// <returns>A copied catalogue of the Gubb components declared by the assemblies.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assemblyPaths"/> is null.</exception>
    /// <exception cref="InvalidDataException">An existing assembly cannot be read or contains invalid component metadata.</exception>
    public static GubbComponentDeclarations ReadAssemblies(IEnumerable<string> assemblyPaths)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);
        string[] paths = assemblyPaths.Select(Path.GetFullPath).Distinct(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        var components = new List<GubbComponentDeclaration>();
        foreach (string path in paths)
        {
            if (!File.Exists(path)) continue;
            try { components.AddRange(ReadAssembly(path)); }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            {
                throw new InvalidDataException($"Could not read Gubb component metadata from reference assembly '{path}'. {error.Message}", error);
            }
        }
        return new GubbComponentDeclarations(components);
    }

    /// <summary>Writes the data-only declarations used by a compiler process.</summary>
    /// <param name="destination">The writable destination stream.</param>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> is null.</exception>
    public void Write(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        JsonSerializer.Serialize(destination, Components);
    }

    /// <summary>Reads a data-only declaration catalogue from a compiler input stream.</summary>
    /// <param name="source">The JSON stream containing component declarations. The stream is read from its current position.</param>
    /// <returns>A validated, copied catalogue.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="InvalidDataException">The input exceeds 4 MiB, is not valid JSON, or contains invalid declarations.</exception>
    public static GubbComponentDeclarations Read(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var bounded = new MemoryStream();
        byte[] buffer = new byte[8192];
        int count;
        while ((count = source.Read(buffer)) != 0)
        {
            if (bounded.Length + count > MaximumJsonBytes) throw new InvalidDataException("Component declaration input exceeds 4 MB.");
            bounded.Write(buffer, 0, count);
        }
        GubbComponentDeclaration[] components;
        try
        {
            components = JsonSerializer.Deserialize<GubbComponentDeclaration[]>(bounded.ToArray())
                ?? throw new InvalidDataException("Component declaration input is null or empty.");
        }
        catch (JsonException error) { throw new InvalidDataException("Component declaration input is not valid JSON.", error); }
        try { return new GubbComponentDeclarations(components); }
        catch (ArgumentException error) { throw new InvalidDataException(error.Message, error); }
    }

    /// <summary>Resolves an explicit key or a unique compiler-specific authored name.</summary>
    /// <remarks>When no authored name is declared for the compiler, the final key segment can be used as a short name unless that compiler is overridden.</remarks>
    /// <param name="name">The namespaced component key or authored name.</param>
    /// <param name="compiler">The compiler identifier used to resolve an authored name.</param>
    /// <returns>The matching component declaration.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> or <paramref name="compiler"/> is null, empty or whitespace.</exception>
    /// <exception cref="KeyNotFoundException">No component matches the name.</exception>
    /// <exception cref="InvalidOperationException">The name matches more than one component.</exception>
    public GubbComponentDeclaration Resolve(string name, string compiler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(compiler);
        GubbComponentDeclaration? exact = Components.SingleOrDefault(component => StringComparer.Ordinal.Equals(component.Key, name));
        if (exact is not null) return exact;

        GubbComponentDeclaration[] matches = Components.Where(component =>
            component.MarkupNames.Any(markup => StringComparer.Ordinal.Equals(markup.Compiler, compiler) &&
                StringComparer.Ordinal.Equals(markup.Name, name)) ||
            (!(component.ShortNameOverrides ?? []).Contains(compiler, StringComparer.Ordinal) &&
                StringComparer.Ordinal.Equals(component.Key[(component.Key.LastIndexOf('.') + 1)..], name))).ToArray();
        if (matches.Length == 1) return matches[0];
        if (matches.Length == 0) throw new KeyNotFoundException($"No component matches '{name}'.");
        string candidates = string.Join(", ", matches.Select(component => component.Key).Order(StringComparer.Ordinal));
        throw new InvalidOperationException($"Component name '{name}' is ambiguous. Use one of: {candidates}.");
    }

    private static IEnumerable<GubbComponentDeclaration> ReadAssembly(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata) yield break;
        MetadataReader reader = pe.GetMetadataReader();
        if (!ReferencesDeclarationAttributes(reader)) yield break;
        string assemblyName = reader.IsAssembly ? reader.GetString(reader.GetAssemblyDefinition().Name) : Path.GetFileNameWithoutExtension(path);
        foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            string? key = null;
            var names = new List<ComponentMarkupName>();
            foreach (CustomAttributeHandle attributeHandle in type.GetCustomAttributes())
            {
                CustomAttribute attribute = reader.GetCustomAttribute(attributeHandle);
                string attributeName = GetAttributeName(reader, attribute.Constructor);
                if (attributeName == "Gubb.Compilation.GubbComponentAttribute") key = ReadStringArgument(reader, attribute);
                else if (attributeName == "Gubb.Compilation.GubbMarkupNameAttribute")
                {
                    (string compiler, string name) = ReadTwoStringArguments(reader, attribute);
                    names.Add(new(compiler, name));
                }
            }
            if (key is null) continue;
            string typeName = GetTypeName(reader, handle);
            if (!IsPubliclyAccessible(reader, handle))
                throw new InvalidDataException($"Component '{key}' in '{path}' must be a public type to be referenced by generated code.");
            var properties = new List<GubbBindableProperty>();
            foreach (PropertyDefinitionHandle propertyHandle in type.GetProperties())
            {
                PropertyDefinition property = reader.GetPropertyDefinition(propertyHandle);
                MethodDefinitionHandle setterHandle = property.GetAccessors().Setter;
                foreach (CustomAttributeHandle attributeHandle in property.GetCustomAttributes())
                {
                    CustomAttribute attribute = reader.GetCustomAttribute(attributeHandle);
                    if (GetAttributeName(reader, attribute.Constructor) != "Gubb.Compilation.GubbBindableAttribute") continue;
                    string propertyName = reader.GetString(property.Name);
                    if (setterHandle.IsNil || !HasWritablePublicSetter(reader, property, setterHandle))
                        throw new InvalidDataException($"Bindable property '{typeName}.{propertyName}' in '{path}' must have a public, non-static setter, no index parameters and no init-only modifier.");
                    (string? explicitDescriptorName, bool hasExplicitDescriptor, bool twoWay) = ReadBindableOptions(reader, attribute);
                    if (hasExplicitDescriptor && string.IsNullOrWhiteSpace(explicitDescriptorName))
                        throw new InvalidDataException($"Bindable property '{typeName}.{propertyName}' in '{path}' has a blank explicit descriptor name.");
                    if (twoWay && hasExplicitDescriptor)
                        throw new InvalidDataException($"Bindable property '{typeName}.{propertyName}' in '{path}' cannot combine the explicit descriptor constructor with TwoWay = true.");
                    string? descriptorName = twoWay ? propertyName + "Property" : explicitDescriptorName;
                    if (descriptorName is not null && !Gubb.Html.HtmlBindingPlan.IsIdentifier(descriptorName))
                        throw new InvalidDataException($"Bindable property '{typeName}.{propertyName}' in '{path}' names invalid descriptor member '{descriptorName}'.");
                    if (descriptorName is not null && !HasPublicStaticDescriptor(reader, type, descriptorName))
                    {
                        if (twoWay)
                            throw new InvalidDataException($"Bindable property '{typeName}.{propertyName}' in '{path}' requests TwoWay = true, but generated descriptor '{descriptorName}' is missing. Enable the control binding generator in the component project.");
                        throw new InvalidDataException($"Bindable property '{typeName}.{propertyName}' in '{path}' names '{descriptorName}', which is not a public static field or property on the component type.");
                    }
                    properties.Add(new(propertyName, descriptorName));
                    break;
                }
            }
            yield return new GubbComponentDeclaration(key, assemblyName, typeName,
                Array.AsReadOnly(names.ToArray()), Array.AsReadOnly(properties.ToArray()));
        }
    }

    private static bool HasWritablePublicSetter(MetadataReader reader, PropertyDefinition property,
        MethodDefinitionHandle setterHandle)
    {
        MethodDefinition setter = reader.GetMethodDefinition(setterHandle);
        if ((setter.Attributes & System.Reflection.MethodAttributes.MemberAccessMask) != System.Reflection.MethodAttributes.Public ||
            (setter.Attributes & System.Reflection.MethodAttributes.Static) != 0)
            return false;

        var provider = MetadataTypeNameProvider.Instance;
        MethodSignature<string> propertySignature = property.DecodeSignature(provider, genericContext: null);
        MethodSignature<string> setterSignature = setter.DecodeSignature(provider, genericContext: null);
        return propertySignature.ParameterTypes.Length == 0 &&
            setterSignature.ParameterTypes.Length == 1 &&
            !setterSignature.ReturnType.Contains("System.Runtime.CompilerServices.IsExternalInit", StringComparison.Ordinal);
    }

    private sealed class MetadataTypeNameProvider : ISignatureTypeProvider<string, object?>
    {
        internal static MetadataTypeNameProvider Instance { get; } = new();

        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "function pointer";
        public string GetGenericInstantiation(string genericType, System.Collections.Immutable.ImmutableArray<string> typeArguments) =>
            $"{genericType}<{string.Join(",", typeArguments)}>";
        public string GetGenericMethodParameter(object? genericContext, int index) => $"!!{index}";
        public string GetGenericTypeParameter(object? genericContext, int index) => $"!{index}";
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) =>
            isRequired ? $"modreq({modifier}) {unmodifiedType}" : $"modopt({modifier}) {unmodifiedType}";
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            GetTypeName(reader, handle);
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            TypeReference type = reader.GetTypeReference(handle);
            string ns = reader.GetString(type.Namespace);
            string name = reader.GetString(type.Name);
            return ns.Length == 0 ? name : $"{ns}.{name}";
        }
        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext,
            TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }

    private static bool IsPubliclyAccessible(MetadataReader reader, TypeDefinitionHandle handle)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        while (true)
        {
            System.Reflection.TypeAttributes visibility = type.Attributes & System.Reflection.TypeAttributes.VisibilityMask;
            bool isTopLevel = type.GetDeclaringType().IsNil;
            if (isTopLevel ? visibility != System.Reflection.TypeAttributes.Public : visibility != System.Reflection.TypeAttributes.NestedPublic)
                return false;
            TypeDefinitionHandle declaringType = type.GetDeclaringType();
            if (declaringType.IsNil) return true;
            type = reader.GetTypeDefinition(declaringType);
        }
    }

    private static bool HasPublicStaticDescriptor(MetadataReader reader, TypeDefinition type, string name)
    {
        foreach (FieldDefinitionHandle fieldHandle in type.GetFields())
        {
            FieldDefinition field = reader.GetFieldDefinition(fieldHandle);
            if (StringComparer.Ordinal.Equals(reader.GetString(field.Name), name) &&
                (field.Attributes & (System.Reflection.FieldAttributes.Public | System.Reflection.FieldAttributes.Static)) ==
                (System.Reflection.FieldAttributes.Public | System.Reflection.FieldAttributes.Static))
                return true;
        }
        foreach (PropertyDefinitionHandle propertyHandle in type.GetProperties())
        {
            PropertyDefinition property = reader.GetPropertyDefinition(propertyHandle);
            if (!StringComparer.Ordinal.Equals(reader.GetString(property.Name), name)) continue;
            MethodDefinitionHandle accessor = property.GetAccessors().Getter;
            if (accessor.IsNil) continue;
            System.Reflection.MethodAttributes attributes = reader.GetMethodDefinition(accessor).Attributes;
            if ((attributes & (System.Reflection.MethodAttributes.Public | System.Reflection.MethodAttributes.Static)) ==
                (System.Reflection.MethodAttributes.Public | System.Reflection.MethodAttributes.Static))
                return true;
        }
        return false;
    }

    private static bool ReferencesDeclarationAttributes(MetadataReader reader)
    {
        foreach (TypeReferenceHandle handle in reader.TypeReferences)
        {
            TypeReference type = reader.GetTypeReference(handle);
            if (reader.GetString(type.Namespace) == "Gubb.Compilation" &&
                reader.GetString(type.Name) is "GubbComponentAttribute" or "GubbMarkupNameAttribute" or "GubbBindableAttribute")
                return true;
        }
        return false;
    }

    private static string GetAttributeName(MetadataReader reader, EntityHandle constructor)
    {
        EntityHandle declaringType = constructor.Kind switch
        {
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
            _ => default
        };
        return declaringType.Kind switch
        {
            HandleKind.TypeReference => GetFullName(reader, reader.GetTypeReference((TypeReferenceHandle)declaringType).Namespace,
                reader.GetTypeReference((TypeReferenceHandle)declaringType).Name),
            HandleKind.TypeDefinition => GetTypeName(reader, (TypeDefinitionHandle)declaringType),
            _ => ""
        };
    }

    private static string GetTypeName(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var names = new Stack<string>();
        TypeDefinitionHandle current = handle;
        TypeDefinition type = reader.GetTypeDefinition(current);
        names.Push(reader.GetString(type.Name));
        while (!(current = type.GetDeclaringType()).IsNil)
        {
            type = reader.GetTypeDefinition(current);
            names.Push(reader.GetString(type.Name));
        }
        string namespaceName = reader.GetString(type.Namespace);
        return namespaceName.Length == 0 ? string.Join('.', names) : namespaceName + "." + string.Join('.', names);
    }

    private static string GetFullName(MetadataReader reader, StringHandle ns, StringHandle name)
    {
        string namespaceName = reader.GetString(ns);
        return namespaceName.Length == 0 ? reader.GetString(name) : namespaceName + "." + reader.GetString(name);
    }

    private static string ReadStringArgument(MetadataReader reader, CustomAttribute attribute)
        => ReadArguments(reader, attribute).FirstOrDefault() ?? "";

    private static (string? DescriptorName, bool HasExplicitDescriptor, bool TwoWay) ReadBindableOptions(MetadataReader reader, CustomAttribute attribute)
    {
        BlobReader blob = reader.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1) throw new InvalidDataException("A GubbBindable attribute has an invalid metadata header.");

        MethodSignature<string> signature = attribute.Constructor.Kind switch
        {
            HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor)
                .DecodeMethodSignature(MetadataTypeNameProvider.Instance, genericContext: null),
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor)
                .DecodeSignature(MetadataTypeNameProvider.Instance, genericContext: null),
            _ => throw new InvalidDataException("A GubbBindable attribute has an unsupported constructor reference.")
        };
        bool hasExplicitDescriptor = signature.ParameterTypes.Length == 1;
        string? descriptorName = signature.ParameterTypes.Length switch
        {
            0 => null,
            1 when signature.ParameterTypes[0] is "String" or "System.String" => blob.ReadSerializedString(),
            _ => throw new InvalidDataException("A GubbBindable attribute has an unsupported constructor signature.")
        };

        ushort namedArgumentCount = blob.ReadUInt16();
        bool twoWay = false;
        for (int index = 0; index < namedArgumentCount; index++)
        {
            byte kind = blob.ReadByte();
            byte argumentType = blob.ReadByte();
            string? name = blob.ReadSerializedString();
            if (kind != 0x54 || argumentType != 0x02 || name != "TwoWay")
                throw new InvalidDataException("A GubbBindable attribute contains an unsupported named argument.");
            twoWay = blob.ReadByte() != 0;
        }
        if (blob.RemainingBytes != 0)
            throw new InvalidDataException("A GubbBindable attribute contains trailing metadata.");
        return (descriptorName, hasExplicitDescriptor, twoWay);
    }

    private static (string First, string Second) ReadTwoStringArguments(MetadataReader reader, CustomAttribute attribute)
    {
        string[] values = ReadArguments(reader, attribute);
        return (values.ElementAtOrDefault(0) ?? "", values.ElementAtOrDefault(1) ?? "");
    }

    private static string[] ReadArguments(MetadataReader reader, CustomAttribute attribute)
    {
        BlobReader blob = reader.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() != 1) return [];
        var values = new List<string>();
        while (blob.RemainingBytes >= 4)
        {
            string? value = blob.ReadSerializedString();
            if (value is null) break;
            values.Add(value);
        }
        return values.ToArray();
    }

}
