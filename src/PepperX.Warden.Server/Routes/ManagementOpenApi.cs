namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using PepperX.Warden.Core.Database;
    using WatsonWebserver.Core.OpenApi;

    /// <summary>
    /// OpenAPI helpers for the management routes (W15.4): component schemas built by reflection from the Core models
    /// (camelCase, string enums, properties marked <see cref="JsonIgnoreAttribute"/> left out, so secrets never appear
    /// in the document), one <c>{Model}EnumerationResult</c> schema per listed model, and the standard response sets.
    /// </summary>
    public static class ManagementOpenApi
    {
        /// <summary>
        /// Name of the error body schema.
        /// </summary>
        public const string ErrorSchema = "ErrorResponse";

        /// <summary>
        /// Add a schema for a type, and for every model type it references, to the document's components.
        /// </summary>
        /// <param name="schemas">The document's schemas.</param>
        /// <param name="type">Type.</param>
        /// <param name="name">Schema name, or null for the type name.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static void AddSchema(Dictionary<string, OpenApiSchemaMetadata> schemas, Type type, string? name = null)
        {
            ArgumentNullException.ThrowIfNull(schemas);
            ArgumentNullException.ThrowIfNull(type);
            string key = name ?? type.Name;
            if (schemas.ContainsKey(key)) return;
            OpenApiSchemaMetadata schema = new OpenApiSchemaMetadata();
            schema.Type = "object";
            schema.Properties = new Dictionary<string, OpenApiSchemaMetadata>();
            schemas[key] = schema;
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length > 0) continue;
                if (property.GetCustomAttribute<JsonIgnoreAttribute>() != null) continue;
                schema.Properties[JsonNamingPolicy.CamelCase.ConvertName(property.Name)] = Describe(schemas, property.PropertyType);
            }
        }

        /// <summary>
        /// Add the enumeration result schema for a listed model.
        /// </summary>
        /// <param name="schemas">The document's schemas.</param>
        /// <param name="model">Model schema name (already added).</param>
        public static void AddEnumeration(Dictionary<string, OpenApiSchemaMetadata> schemas, string model)
        {
            ArgumentNullException.ThrowIfNull(schemas);
            string key = model + "EnumerationResult";
            if (schemas.ContainsKey(key)) return;
            OpenApiSchemaMetadata schema = new OpenApiSchemaMetadata();
            schema.Type = "object";
            schema.Properties = new Dictionary<string, OpenApiSchemaMetadata>();
            schema.Properties["success"] = OpenApiSchemaMetadata.Create("boolean", null);
            schema.Properties["maxResults"] = OpenApiSchemaMetadata.Integer("int32");
            schema.Properties["skip"] = OpenApiSchemaMetadata.Integer("int32");
            schema.Properties["continuationToken"] = OpenApiSchemaMetadata.String(null);
            schema.Properties["endOfResults"] = OpenApiSchemaMetadata.Create("boolean", null);
            schema.Properties["totalRecords"] = OpenApiSchemaMetadata.Integer("int64");
            schema.Properties["recordsRemaining"] = OpenApiSchemaMetadata.Integer("int64");
            schema.Properties["totalMs"] = OpenApiSchemaMetadata.Number("double");
            schema.Properties["objects"] = OpenApiSchemaMetadata.CreateArray(OpenApiSchemaMetadata.CreateRef(model));
            schemas[key] = schema;
        }

        /// <summary>
        /// Path parameter.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <param name="name">Parameter name.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata Path(OpenApiRouteMetadata openApi, string name)
        {
            return openApi.WithParameter(OpenApiParameterMetadata.Path(name, name + " (record ID)", null));
        }

        /// <summary>
        /// Tenant path parameter.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata Tenant(OpenApiRouteMetadata openApi)
        {
            return openApi.WithParameter(OpenApiParameterMetadata.Path("tenantGuid", "Tenant ID", null));
        }

        /// <summary>
        /// The error responses every authenticated route can return.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata Errors(OpenApiRouteMetadata openApi)
        {
            OpenApiSchemaMetadata error = OpenApiSchemaMetadata.CreateRef(ErrorSchema);
            return openApi
                .WithResponse(400, OpenApiResponseMetadata.Json("Invalid request", error))
                .WithResponse(401, OpenApiResponseMetadata.Json("Not authenticated (error NotAuthorized)", error))
                .WithResponse(403, OpenApiResponseMetadata.Json("Not authorized", error))
                .WithResponse(404, OpenApiResponseMetadata.Json("Not found", error));
        }

        /// <summary>
        /// A GET list route.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <param name="tag">Tag.</param>
        /// <param name="description">Description.</param>
        /// <param name="schema">Model schema name.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata List(OpenApiRouteMetadata openApi, string tag, string description, string schema)
        {
            return Errors(Common(openApi, tag, description)
                .WithParameter(OpenApiParameterMetadata.Query("maxResults", "Page size, 1 to 1000 (default 100)", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("skip", "Records to skip", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("continuationToken", "Token from the previous page", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("ordering", "CreatedAscending, CreatedDescending, NameAscending, or NameDescending (default CreatedDescending)", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("search", "Case-insensitive name or email substring", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("createdAfterUtc", "Only records created at or after this time (ISO 8601, UTC)", false, null))
                .WithParameter(OpenApiParameterMetadata.Query("createdBeforeUtc", "Only records created before this time (ISO 8601, UTC)", false, null))
                .WithResponse(200, OpenApiResponseMetadata.Json("One page", OpenApiSchemaMetadata.CreateRef(schema + "EnumerationResult"))));
        }

        /// <summary>
        /// Document extra query filters on a list or enumerate route.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <param name="filters">Parameter name to description, or null for none.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata Filters(OpenApiRouteMetadata openApi, IReadOnlyDictionary<string, string>? filters)
        {
            ArgumentNullException.ThrowIfNull(openApi);
            if (filters == null) return openApi;
            OpenApiRouteMetadata o = openApi;
            foreach (KeyValuePair<string, string> filter in filters) o = o.WithParameter(OpenApiParameterMetadata.Query(filter.Key, filter.Value, false, null));
            return o;
        }

        /// <summary>
        /// A GET route answering a JSON array of a schema.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <param name="tag">Tag.</param>
        /// <param name="description">Description.</param>
        /// <param name="schema">Element schema name.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata ReadArray(OpenApiRouteMetadata openApi, string tag, string description, string schema)
        {
            return Errors(Common(openApi, tag, description)
                .WithResponse(200, OpenApiResponseMetadata.Json("The records", OpenApiSchemaMetadata.CreateArray(OpenApiSchemaMetadata.CreateRef(schema)))));
        }

        /// <summary>
        /// The English indefinite article for a schema name: <c>an</c> before a vowel, otherwise <c>a</c>.
        /// </summary>
        /// <param name="noun">Noun.</param>
        /// <returns><c>a</c> or <c>an</c>.</returns>
        public static string Article(string noun)
        {
            if (String.IsNullOrEmpty(noun)) return "a";
            return "AEIOUaeiou".IndexOf(noun[0], StringComparison.Ordinal) >= 0 ? "an" : "a";
        }

        /// <summary>
        /// A POST enumerate route.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <param name="tag">Tag.</param>
        /// <param name="description">Description.</param>
        /// <param name="schema">Model schema name.</param>
        /// <param name="querySchema">Body schema name.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata Enumerate(OpenApiRouteMetadata openApi, string tag, string description, string schema, string querySchema = "EnumerationQuery")
        {
            return Errors(Common(openApi, tag, description)
                .WithRequestBody(OpenApiRequestBodyMetadata.Json(OpenApiSchemaMetadata.CreateRef(querySchema), "Query", false))
                .WithResponse(200, OpenApiResponseMetadata.Json("One page", OpenApiSchemaMetadata.CreateRef(schema + "EnumerationResult"))));
        }

        /// <summary>
        /// A GET read route.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <param name="tag">Tag.</param>
        /// <param name="description">Description.</param>
        /// <param name="idParameter">ID parameter name, or null.</param>
        /// <param name="schema">Response schema name.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata Read(OpenApiRouteMetadata openApi, string tag, string description, string? idParameter, string schema)
        {
            OpenApiRouteMetadata o = Common(openApi, tag, description);
            if (idParameter != null) o = Path(o, idParameter);
            return Errors(o.WithResponse(200, OpenApiResponseMetadata.Json("The record", OpenApiSchemaMetadata.CreateRef(schema))));
        }

        /// <summary>
        /// A create or update route.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <param name="tag">Tag.</param>
        /// <param name="description">Description.</param>
        /// <param name="requestSchema">Body schema name, or null for no body.</param>
        /// <param name="responseSchema">Response schema name.</param>
        /// <param name="status">Success status.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata Write(OpenApiRouteMetadata openApi, string tag, string description, string? requestSchema, string responseSchema, int status)
        {
            OpenApiRouteMetadata o = Common(openApi, tag, description);
            if (requestSchema != null) o = o.WithRequestBody(OpenApiRequestBodyMetadata.Json(OpenApiSchemaMetadata.CreateRef(requestSchema), requestSchema, true));
            return Errors(o
                .WithResponse(status, OpenApiResponseMetadata.Json(status == 201 ? "Created" : "Done", OpenApiSchemaMetadata.CreateRef(responseSchema)))
                .WithResponse(409, OpenApiResponseMetadata.Json("Conflict, protected, or built-in record", OpenApiSchemaMetadata.CreateRef(ErrorSchema))));
        }

        /// <summary>
        /// A route answering 204.
        /// </summary>
        /// <param name="openApi">Metadata.</param>
        /// <param name="tag">Tag.</param>
        /// <param name="description">Description.</param>
        /// <returns>The metadata.</returns>
        public static OpenApiRouteMetadata NoContent(OpenApiRouteMetadata openApi, string tag, string description)
        {
            return Errors(Common(openApi, tag, description)
                .WithResponse(204, OpenApiResponseMetadata.NoContent())
                .WithResponse(409, OpenApiResponseMetadata.Json("Conflict, protected, or built-in record", OpenApiSchemaMetadata.CreateRef(ErrorSchema))));
        }

        private static OpenApiRouteMetadata Common(OpenApiRouteMetadata openApi, string tag, string description)
        {
            OpenApiRouteMetadata o = openApi.WithTag(tag).WithDescription(description);
            return o;
        }

        private static OpenApiSchemaMetadata Describe(Dictionary<string, OpenApiSchemaMetadata> schemas, Type type)
        {
            Type? nullable = Nullable.GetUnderlyingType(type);
            OpenApiSchemaMetadata schema;
            if (nullable != null)
            {
                schema = Describe(schemas, nullable);
                return schema;
            }

            if (type == typeof(string)) return OpenApiSchemaMetadata.String(null);
            if (type == typeof(bool)) return OpenApiSchemaMetadata.Create("boolean", null);
            if (type == typeof(int) || type == typeof(short)) return OpenApiSchemaMetadata.Integer("int32");
            if (type == typeof(long)) return OpenApiSchemaMetadata.Integer("int64");
            if (type == typeof(double) || type == typeof(float) || type == typeof(decimal)) return OpenApiSchemaMetadata.Number("double");
            if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) return OpenApiSchemaMetadata.String("date-time");
            if (type.IsEnum)
            {
                schema = OpenApiSchemaMetadata.String(null);
                schema.Enum = new List<object>();
                foreach (string value in Enum.GetNames(type)) schema.Enum.Add(JsonNamingPolicy.CamelCase.ConvertName(value));
                return schema;
            }

            if (type == typeof(object)) return OpenApiSchemaMetadata.Create("object", null);
            if (typeof(IDictionary).IsAssignableFrom(type)) return OpenApiSchemaMetadata.Create("object", null);
            if (type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
            {
                Type? element = type.IsArray ? type.GetElementType() : (type.IsGenericType ? type.GetGenericArguments()[0] : null);
                return OpenApiSchemaMetadata.CreateArray(element == null ? OpenApiSchemaMetadata.Create("object", null) : Describe(schemas, element));
            }

            if (type.IsClass && type.Namespace != null && type.Namespace.StartsWith("PepperX", StringComparison.Ordinal) && !type.IsGenericType)
            {
                AddSchema(schemas, type);
                return OpenApiSchemaMetadata.CreateRef(type.Name);
            }

            return OpenApiSchemaMetadata.Create("object", null);
        }
    }
}
