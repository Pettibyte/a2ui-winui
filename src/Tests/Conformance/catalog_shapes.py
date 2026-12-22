"""Generate C# authoring records, not validators. Used by generate_basic.py --catalog."""
import json
import re

SCALARS = {'string': 'string', 'integer': 'long', 'number': 'double', 'boolean': 'bool'}
DYNAMIC = {'DynamicString': 'string', 'DynamicBoolean': 'bool', 'DynamicNumber': 'double',
           'DynamicStringList': 'IReadOnlyList<string>', 'DynamicValue': 'JsonNode'}
COMMON = 'common_types.json#/$defs/'


def member(name, used):
    value = name[:1].upper() + name[1:]
    if not re.fullmatch('[A-Z][a-zA-Z0-9_]*', value) or value in used:
        raise ValueError(f'Explicit C# mapping required for {name}')
    used.add(value)
    return value


def fields(schema):
    result = {}
    required = set()
    for part in [schema, *schema.get('allOf', [])]:
        for key, value in part.get('properties', {}).items():
            if key in result and result[key] != value:
                raise ValueError(f'Conflicting property {key}')
            result[key] = value
        required.update(part.get('required', []))
    return result, required


class Shapes:
    """Project the safe, statically known portion. Preserve open unions as detached JSON."""

    def __init__(self, document, name, builtin=False):
        self.call_key = 'Protocol.EnvelopeKeys.Call' if builtin else '"@call"'
        self.document = document
        self.names = set()
        self.name = member(name, self.names)
        self.lines = []

    def field(self, name, schema, seen=()):
        ref = schema.get('$ref', '')
        if ref.startswith('#/$defs/') and ref not in seen:
            return self.field(name, self.document['$defs'][ref[8:]], (*seen, ref))
        common = ref[len(COMMON):] if ref.startswith(COMMON) else None
        if 'allOf' in schema:
            refs = [s for s in schema['allOf'] if '$ref' in s]
            if len(refs) == 1:
                return self.field(name, refs[0], seen)
        choices = schema.get('oneOf', [])
        if len(choices) == 3 and choices[0].get('type') == 'string' and {
                s.get('$ref') for s in choices[1:]} == {COMMON + 'DataBinding', COMMON + 'FunctionCall'}:
            common = 'DynamicString'
        if common in DYNAMIC:
            kind = DYNAMIC[common]
            literal = {'JsonNode': 'v?.DeepClone()', 'IReadOnlyList<string>':
                       'new JsonArray(v.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray())'}
            return f'CatalogValue<{kind}>', '$.ToJson(v => ' + literal.get(kind, 'JsonValue.Create(v)') + ')'
        if common == 'ChildList':
            return 'CatalogChildren', '$.ToJson()'
        if common in ('Child', 'ComponentId'):
            return 'string', '$'
        if common in ('Action', 'FunctionCall', 'DataBinding'):
            return 'JsonObject', '$.DeepClone()'
        kind = schema.get('type')
        if kind == 'string' and schema.get('enum'):
            enum = member(name + 'Option', self.names)
            used = {enum}
            values = [(member(v, used), json.dumps(v)) for v in schema['enum']]
            self.lines.extend([f'    public enum {enum} {{ ' + ', '.join(k for k, _ in values) + ' }',
                               f'    private static string Wire({enum} value) => value switch', '    {'])
            self.lines.extend(f'        {enum}.{k} => {v},' for k, v in values)
            self.lines.extend(['        _ => throw new ArgumentOutOfRangeException(nameof(value)),', '    };', ''])
            return enum, 'Wire($)'
        if isinstance(kind, str) and kind in SCALARS:
            return SCALARS[kind], '$'
        if kind == 'array' and schema.get('items'):
            item, encode = self.field(name + 'Item', schema['items'], seen)
            return f'IReadOnlyList<{item}>', ('new JsonArray($.Select(element => (JsonNode?)' +
                                             encode.replace('$', 'element') + ').ToArray())')
        if kind == 'object' and schema.get('properties') and schema.get('additionalProperties') is False:
            self.record(name, schema)
            return name, '$.ToJson()'
        return 'JsonNode', '$?.DeepClone()'

    def record(self, name, schema, component=None, function=None):
        member(name, self.names)
        props, required = fields(schema)
        used = {name, 'ToJson', 'Fields', 'EqualityContract', 'GetHashCode', 'Equals', 'ToString',
                'PrintMembers', 'Clone'}
        declarations, keys, assignments = [], [], []
        for key, prop in props.items():
            if component and key == 'component':
                continue
            field = member(key, used)
            kind, encode = self.field(name + field, prop)
            mandatory = key in required
            prefix, suffix = ('required ', '') if mandatory else ('', '?')
            declarations.append(f'        public {prefix}{kind}{suffix} {field} {{ get; init; }}')
            writer = encode.replace('$', 'input')
            keys.append(f'            public static CatalogField<{kind}> {field} {{ get; }} = '
                        f'new({json.dumps(key)}, {str(mandatory).lower()}, static input => {writer});')
            value = 'this.' + field if mandatory else 'value' + field
            conditional = '' if mandatory else f'if (this.{field} is {{ }} value{field}) '
            assignments.append(f'            {conditional}Fields.{field}.Set(result, {value});')
        self.lines.extend([f'    public sealed record {name}', '    {', '        public static class Fields',
                           '        {', *keys, '        }', '', *declarations, '',
                           '        /// <summary>Encode a fresh wire object. Host validation still applies.</summary>',
                           '        public JsonObject ToJson()', '        {', '            var result = new JsonObject();'])
        if component:
            self.lines.append(f'            result["component"] = {json.dumps(component)};')
        self.lines.extend(assignments)
        if function:
            args = ', ["args"] = result' if schema else ''
            self.lines.append('            return new JsonObject { [' + self.call_key + '] = ' + json.dumps(function) + args + ' };')
        else:
            self.lines.append('            return result;')
        self.lines.extend(['        }', '    }', ''])

    def generate(self):
        for key, spec in sorted(self.document.get('components', {}).items()):
            self.record(member(key, set()) + 'Props', spec, component=key)
        for key, spec in sorted(self.document.get('functions', {}).items()):
            self.record(member(key, set()) + 'Args', fields(spec)[0].get('args', {}), function=key)
        return ['/// <summary>Typed inputs for components and calls. Open unions retain their JSON representation.</summary>',
                f'public static class {self.name}', '{', *self.lines, '}', '']
