// Wire model projections. WireSchemas.Messages(ProtocolVersions.V1) exports the sender contract,
// not the renderer's stricter resource, host-authority or stream-state checks.
// Descriptions follow the pinned A2UI specification (see THIRD-PARTY-NOTICES.md).
using System.Text.Json.Nodes;

namespace A2UI.WinUI.Protocol;

/// <summary>Builds the two message schemas from local field, operation and common type models.</summary>
internal static class WireSchemas
{
    private const string MessageTitle = "A2UI Message Schema";
    private const string MessageDescription = "Describes a JSON payload for an A2UI message, which is used to dynamically construct and update user interfaces.";
    private const string RenderId = "The unique identifier for the UI surface to be rendered.";
    private const string CurrentRenderId = "The unique identifier for the UI surface to be rendered. It must be unique among active surfaces on the renderer.";
    private const string UpdateId = "The unique identifier for the UI surface to be updated.";
    private const string ModelId = "The unique identifier for the UI surface this data model update applies to.";
    private const string DeleteId = "The unique identifier for the UI surface to be deleted.";
    private const string Update = "Updates a surface with a new set of components.";
    private const string Delete = "Signals the client to delete the surface identified by 'surfaceId'.";
    private const string Created = " The createSurface message MUST have been previously sent for this surfaceId.";
    private const string PathDescription = "An optional path to a location within the data model (e.g., '/user/name'). If omitted, or set to '/', ";

    internal static JsonObject Messages(string version) => version switch
    {
        ProtocolVersions.V08 => Legacy(),
        ProtocolVersions.V1 => Current(),
        _ => throw new NotSupportedException(),
    };

    private static JsonObject Document(string file, string title, string description) => new()
    {
        ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
        ["$id"] = $"https://a2ui.org/specification/v1_0/{file}.json",
        ["title"] = title, ["description"] = description,
    };

    private static JsonObject Describe(JsonObject schema, string? description)
    {
        if (description != null) schema.Add("description", description);
        return schema;
    }

    private static JsonObject Scalar(string type, string? description = null) => Describe(new() { ["type"] = type }, description);
    private static JsonObject Text(string? description = null) => Scalar("string", description);
    private static JsonObject Ref(string name, string? description = null, string file = "") =>
        Describe(new() { ["$ref"] = $"{file}#/$defs/{name}" }, description);
    private static JsonObject CommonRef(string name, string? description = null) => Ref(name, description, "common_types.json");
    private static JsonObject Const(string value) => new() { ["const"] = value };
    private static JsonObject ListOf(JsonObject item, string? description = null, bool nonempty = false)
    {
        var list = Scalar("array", description);
        list.Add("items", item);
        if (nonempty) list.Add("minItems", 1);
        return list;
    }

    private static JsonObject Record(string? description, JsonObject fields, params string[] required)
    {
        var model = Scalar("object", description);
        model.Add("properties", fields);
        if (required.Length > 0) model.Add("required", new JsonArray(required.Select(key => JsonValue.Create(key)).ToArray()));
        return model;
    }

    private static JsonObject Closed(string? description, JsonObject fields, params string[] required)
    {
        var model = Record(description, fields, required);
        model.Add("additionalProperties", false);
        return model;
    }

    private static JsonObject Map(string description, JsonNode values) => new()
    {
        ["type"] = "object", ["description"] = description, ["additionalProperties"] = values,
    };

    private static JsonObject Entry(bool nested)
    {
        var fields = new JsonObject
        {
            ["key"] = Text(nested ? null : "The key for this data entry."),
            ["valueString"] = Text(), ["valueNumber"] = Scalar("number"), ["valueBoolean"] = Scalar("boolean"),
        };
        if (!nested) fields.Add("valueMap", ListOf(Entry(true), "Represents a map as an adjacency list."));
        var name = nested ? "One entry in the map." : "A single data entry.";
        return Closed(name + " Exactly one 'value*' property should be provided alongside the key.", fields, "key");
    }

    private static JsonObject Legacy()
    {
        var component = Closed("Represents a *single* component in a UI widget tree. This component could be one of many supported types.", new()
        {
            ["id"] = Text("The unique identifier for this component."),
            ["weight"] = Scalar("number", "The relative weight of this component within a Row or Column. This corresponds to the CSS 'flex-grow' property. Note: this may ONLY be set when the component is a direct descendant of a Row or Column."),
            ["component"] = Map("A wrapper object that MUST contain exactly one key, which is the name of the component type (e.g., 'Heading'). The value is an object containing the properties for that specific component.", true),
        }, "id", "component");
        var document = Closed(MessageDescription + " A message MUST contain exactly ONE of the action properties: 'beginRendering', 'surfaceUpdate', 'dataModelUpdate', or 'deleteSurface'.", new()
        {
            ["beginRendering"] = Closed("Signals the client to begin rendering a surface with a root component and specific styles.", new()
            {
                ["surfaceId"] = Text(RenderId),
                ["catalogId"] = Text("The identifier of the component catalog to use for this surface. If omitted, the client MUST default to the standard catalog for this A2UI version (https://a2ui.org/specification/v0_8/standard_catalog_definition.json)."),
                ["root"] = Text("The ID of the root component to render."),
                ["styles"] = Map("Styling information for the UI.", true),
            }, "root", "surfaceId"),
            ["surfaceUpdate"] = Closed(Update, new()
            {
                ["surfaceId"] = Text(UpdateId + " If you are adding a new surface this *must* be a new, unique identified that has never been used for any existing surfaces shown."),
                ["components"] = ListOf(component, "A list containing all UI components for the surface.", true),
            }, "surfaceId", "components"),
            ["dataModelUpdate"] = Closed("Updates the data model for a surface.", new()
            {
                ["surfaceId"] = Text(ModelId), ["path"] = Text(PathDescription + "the entire data model will be replaced."),
                ["contents"] = ListOf(Entry(false), "An array of data entries. Each entry must contain a 'key' and exactly one corresponding typed 'value*' property."),
            }, "contents", "surfaceId"),
            ["deleteSurface"] = Closed(Delete, new() { ["surfaceId"] = Text(DeleteId) }, "surfaceId"),
        });
        document.Add("title", MessageTitle);
        return document;
    }

    private static JsonObject Current()
    {
        var document = Document("agent_to_renderer", MessageTitle, MessageDescription);
        var choices = new JsonArray();
        var definitions = new JsonObject();
        void Operation(string name, JsonObject payload)
        {
            var model = char.ToUpperInvariant(name[0]) + name[1..] + "Message";
            choices.Add(Ref(model));
            definitions.Add(model, Closed(null, new() { ["version"] = Const(ProtocolVersions.V1), [name] = payload }, name, "version"));
        }
        Operation("createSurface", Closed("Signals the renderer to create a new surface and begin rendering it. Creating a surface implicitly instantiates the canonical 'Surface' container component ('common_types.json#/$defs/Surface') with 'child': 'root'. It is an error to create a surface with a surfaceId that is currently active without first deleting it; a surfaceId may be reused after deleteSurface. The component tree and initial data model may be provided inline via 'components' and 'dataModel', or sent later in 'updateComponents' and/or 'updateDataModel' messages for the same surfaceId.", new()
        {
            ["surfaceId"] = Text(CurrentRenderId),
            ["catalogId"] = Text("A string that uniquely identifies the default catalog for this surface. It is recommended to prefix this with an internet domain that you own, to avoid conflicts e.g. 'mycompany.com:somecatalog'. Components that do not explicitly specify @catalogId and function calls that do not explicitly specify catalogId will use this surface-level default catalogId."),
            ["sendDataModel"] = Scalar("boolean", "If true, the renderer will send the full data model of this surface in the metadata of every A2A message sent to the agent that created the surface. Defaults to false."),
            ["components"] = Ref("ComponentsList"), ["dataModel"] = Map("The initial root data model object for the surface.", true),
            ["metadata"] = Closed("Optional surface-level metadata.", new() { ["extensions"] = CommonRef("Extensions") }),
        }, "surfaceId"));
        definitions.Add("Component", new JsonObject
        {
            ["description"] = "A UI component for the surface, combining baseline envelope properties with a component definition validated against its resolved catalog (via @catalogId or the surface default catalogId).",
            ["allOf"] = new JsonArray(CommonRef("ComponentCommon"),
                Record(null, new()
                {
                    ["component"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["not"] = new JsonObject { ["const"] = "Surface" },
                    },
                }, "component")),
        });
        definitions.Add("ComponentsList", ListOf(Ref("Component"), "A list containing UI components for the surface.", true));
        Operation("updateComponents", Closed(Update + " This message can be sent multiple times to update the component tree of an existing surface. One of the components in one of the components lists MUST have an 'id' of 'root' to serve as the root of the component tree." + Created,
            new() { ["surfaceId"] = Text(UpdateId), ["components"] = Ref("ComponentsList") }, "surfaceId", "components"));
        Operation("updateDataModel", Closed("Updates the data model for an existing surface. This message can be sent multiple times to update the data model." + Created, new()
        {
            ["surfaceId"] = Text(ModelId), ["path"] = Text(PathDescription + "refers to the entire data model."),
            ["value"] = Describe(new(), "The data to be updated in the data model. To delete the key/value at 'path', set 'value' explicitly to null."),
        }, "surfaceId", "value"));
        Operation("deleteSurface", Closed("Signals the renderer to delete the surface identified by 'surfaceId'. Deleting an unknown or already-deleted surfaceId is a no-op.",
            new() { ["surfaceId"] = Text(DeleteId) }, "surfaceId"));
        Operation("callRendererFunction", Closed("Signals the renderer to execute a function locally on behalf of the agent.", new()
        {
            ["surfaceId"] = Text("Optional ID of the surface whose data model provides the evaluation context for this call. If omitted, the function executes in a surface-independent root context with an empty data model."),
            ["functionCallId"] = CommonRef("CallId", "Unique ID for this instance of the function call. The renderer MUST copy this ID into the return response."),
            ["callFunction"] = new JsonObject { ["allOf"] = new JsonArray(CommonRef("FunctionCall"), Requires("catalogId")) },
        }, "functionCallId", "callFunction"));
        Operation("agentFunctionResponse", CommonRef("FunctionResponse"));
        document.Add("type", "object");
        document.Add("oneOf", choices);
        document.Add("$defs", definitions);
        return document;
    }

    private static JsonObject Requires(string field) => new() { ["required"] = new JsonArray(field) };

    private static JsonObject Dynamic(string description, params JsonObject[] literals)
    {
        var choices = new JsonArray(literals);
        choices.Add(Ref("DataBinding"));
        choices.Add(Ref("FunctionCall"));
        return new() { ["description"] = description, ["oneOf"] = choices };
    }

    private static JsonObject Accessibility()
    {
        var live = Text("Controls screen reader announcements for dynamic updates (WAI-ARIA aria-live). 'polite' waits for user pause; 'assertive' interrupts immediately for alerts.");
        live.Add("enum", new JsonArray("off", "polite", "assertive"));
        live.Add("default", "off");
        return Closed("Attributes to enhance accessibility when using assistive technologies like screen readers or model understanding.", new()
        {
            ["label"] = Ref("DynamicString", "A short string, typically 1 to 3 words, used by assistive technologies to convey the purpose or intent of an element. For example, an input field might have an accessible label of 'User ID' or a button might be labeled 'Submit'."),
            ["description"] = Ref("DynamicString", "Additional information provided by assistive technologies about an element such as instructions, format requirements, or result of an action. For example, a mute button might have a label of 'Mute' and a description of 'Silences notifications about this conversation'."),
            ["live"] = live,
            ["hidden"] = Ref("DynamicBoolean", "Hides the element and its children from assistive technologies when true. Default is false."),
        });
    }

    private static JsonObject Action()
    {
        var payload = Closed("The event to dispatch to the agent.", new()
        {
            ["name"] = Text("The name of the action to be dispatched to the agent."),
            ["userMessage"] = Ref("DynamicString", "An optional human-readable message describing the action performed by the user, resolved by the renderer and included in the outbound action message."),
            ["context"] = Map("A JSON object containing the key-value pairs for the action context. Values can be literals or paths. Use literal values unless the value must be dynamically bound to the data model. Do NOT use paths for static IDs.", Ref("DynamicValue")),
        }, "name");
        return new()
        {
            ["description"] = "Defines an interaction handler that can either trigger an agent-side event or execute a local renderer-side function.",
            ["oneOf"] = new JsonArray(
                Closed("Triggers an agent-side event.", new() { ["event"] = payload }, "event"),
                Closed("Executes a renderer or agent-side function.", new() { ["functionCall"] = Ref("FunctionCall") }, "functionCall")),
        };
    }

    private static JsonObject IndexFunction()
    {
        var offset = Ref("DynamicNumber", "Optional. An offset to add to the 0-based index (e.g., 1 for 1-based indexing). Defaults to 0.");
        offset.Add("default", 0);
        var args = Record(null, new() { ["offset"] = offset });
        args.Add("unevaluatedProperties", false);
        var index = Record("Returns the 0-based index of the current item when rendering a dynamic list from a template. This function MUST ONLY be available when evaluating template items within a list context.",
            new() { [EnvelopeKeys.Call] = Const(EnvelopeKeys.Index), ["args"] = args }, EnvelopeKeys.Call);
        index.Add("unevaluatedProperties", false);
        index.Add("returnType", "number");
        return index;
    }

    private static JsonObject Response()
    {
        var response = Closed("The return response matching a callAgentFunction or callRendererFunction invocation.", new()
        {
            ["functionCallId"] = Ref("CallId", "The unique ID matching the initiating function call."),
            ["value"] = Describe(new(), "The return value of the function. For functions with returnType 'void', set value to null."),
            ["error"] = Closed("An error object indicating failure of the function execution.",
                new() { ["code"] = Text(), ["message"] = Text() }, "code", "message"),
        }, "functionCallId");
        response.Add("oneOf", new JsonArray(Requires("value"), Requires("error")));
        return response;
    }

    internal static JsonObject CommonTypes()
    {
        var document = Document("common_types", "A2UI Common Types", "Common type definitions used across A2UI schemas.");
        var extensions = Scalar("object", "Optional extension metadata. Keys MUST be Unicode identifiers (UAX #31). Keys starting with 'a2ui_' are reserved for official extensions.");
        extensions.Add("patternProperties", new JsonObject { [@"^[\p{XID_Start}_][\p{XID_Continue}]*$"] = new JsonObject() });
        extensions.Add("additionalProperties", false);
        var literal = Scalar("object");
        literal.Add("propertyNames", new JsonObject { ["not"] = new JsonObject { ["pattern"] = "^@([^@]|$)" } });
        literal.Add("not", new JsonObject { ["anyOf"] = new JsonArray(Requires(EnvelopeKeys.Path), Requires(EnvelopeKeys.Call)) });
        var function = Scalar("object", "Invokes a named function, either a reserved system function (such as @index) or a catalog/agent function validated against its resolved catalog.");
        function.Add("allOf", new JsonArray(
            Ref("FunctionCommon"),
            new JsonObject
            {
                ["oneOf"] = new JsonArray(
                    Ref("IndexSystemFunction"),
                    Closed(null, new()
                    {
                        [EnvelopeKeys.Call] = new JsonObject { ["type"] = "string", ["pattern"] = "^[^@]" },
                        ["catalogId"] = Text(),
                        ["args"] = Map("Arguments passed to the function, validated against the resolved catalog's function schema when declared.", true),
                    }, EnvelopeKeys.Call)
                )
            }
        ));
        var surface = Closed("The reserved canonical container component representing an A2UI surface. The Surface component is immutable and always has 'child': 'root'.",
            new() { ["component"] = Const("Surface"), ["child"] = Const("root") });
        surface.Add("title", "Surface Container Component");
        surface.Add("allowedParents", new JsonArray());
        document["$defs"] = new JsonObject
        {
            ["ComponentId"] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The unique identifier for a component, used for both definitions and references within the same surface.",
                ["pattern"] = Identifier.XidPattern,
            },
            ["CallId"] = Text("The unique identifier for a function call."),
            ["AccessibilityAttributes"] = Accessibility(),
            ["Extensions"] = extensions,
            ["ComponentCommon"] = Record(null, new()
            {
                ["id"] = Ref("ComponentId"),
                [EnvelopeKeys.CatalogId] = Text("The catalog ID for this component, overriding any surface-level default catalogId."),
                [EnvelopeKeys.Accessibility] = Ref("AccessibilityAttributes"),
                [EnvelopeKeys.Metadata] = Closed("Optional component-level metadata for vendor extensions.", new() { ["extensions"] = Ref("Extensions") }),
            }, "id"),
            ["Child"] = Ref("ComponentId", "A reference to a single child component ID."),
            ["ChildList"] = new JsonObject
            {
                ["oneOf"] = new JsonArray(ListOf(Ref("ComponentId"), "A static list of child component IDs."),
                    Closed("A template for generating a dynamic list of children from a data model list. The `componentId` is the component to use as a template.",
                        new() { ["componentId"] = Ref("ComponentId"), ["path"] = Text("The path to the list of component property objects in the data model.") }, "componentId", "path")),
            },
            ["DataBinding"] = Closed(null, new() { [EnvelopeKeys.Path] = Text("A JSON Pointer path to a value in the data model.") }, EnvelopeKeys.Path),
            ["DynamicValue"] = Dynamic("A value that can be a literal, a path, or a function call returning any type.",
                Text(), Scalar("number"), Scalar("boolean"), Scalar("array"), literal),
            ["DynamicString"] = Dynamic("Represents a string", Text()),
            ["DynamicNumber"] = Dynamic("Represents a value that can be either a literal number, a path to a number in the data model, or a function call returning a number.", Scalar("number")),
            ["DynamicBoolean"] = Dynamic("A boolean value that can be a literal, a path, or a function call returning a boolean or a validation result object (coerced to its 'valid' boolean).", Scalar("boolean")),
            ["DynamicStringList"] = Dynamic("Represents a value that can be either a literal array of strings, a path to a string array in the data model, or a function call returning a string array.", ListOf(Text())),
            ["FunctionCommon"] = Record("Baseline envelope properties common to all function calls. Function-specific argument schemas ('args') are defined individually by each function in the active catalog.", new()
            {
                [EnvelopeKeys.Call] = Text("The name of the function to call."),
                ["catalogId"] = Text("The catalog ID for this function, overriding any surface-level default catalogId."),
            }, EnvelopeKeys.Call),
            ["IndexSystemFunction"] = IndexFunction(),
            ["FunctionCall"] = function,
            ["CheckRule"] = Closed("A single validation check rule applied to an input component. The condition function or path evaluates to a structured validation result object or a boolean (which is coerced to a validation result object).", new()
            {
                ["condition"] = Dynamic("Path or function call evaluating to a structured validation result object or a boolean."),
                ["message"] = Text("Optional error message. Overrides the default message returned by a condition function call; used as a fallback when a @path-bound ValidationResult omits message."),
            }, "condition"),
            ["Checkable"] = Record("Properties for components that support renderer-side checks.", new()
            {
                [EnvelopeKeys.Checks] = ListOf(Ref("CheckRule"), "A list of validation check rules to perform on the component."),
            }),
            ["Action"] = Action(),
            ["Surface"] = surface,
            ["FunctionResponse"] = Response(),
        };
        return document;
    }
}
