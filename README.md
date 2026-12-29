# simplic-oxs

## Logging and monitoring (Server 5.0)

`Simplic.OxS.Server` now imports `Simplic.OxS.Logging.Extension` 1.1.126.1228. Bootstrap registers
the extension and HTTP error-payload middleware. The old framework logging/telemetry names have
been removed; upgrading services and shared libraries must use the extracted types directly.

| Previous framework type | Extracted type |
|---|---|
| `Simplic.OxS.Server.Extensions.LoggingExtension` | `Simplic.OxS.Logging.Extension.LoggingExtension` |
| `Simplic.OxS.Server.Settings.MonitoringSettings` | `Simplic.OxS.Logging.Extension.MonitoringSettings` |
| `Simplic.OxS.Server.Telemetry.TelemetryService` | `Simplic.OxS.Logging.Extension.Telemetry.TelemetryService` |
| `Simplic.OxS.Server.Middleware.TelemetryMiddleware` | `Simplic.OxS.Logging.Extension.Telemetry.TelemetryMiddleware` |
| `Simplic.OxS.Server.Themes.ColorUtil` | `Simplic.OxS.Logging.Extension.Themes.ColorUtil` |

Update namespace imports, options/DI registrations and middleware references as needed.
Rebuild shared libraries that referenced the removed types. Bootstrap still configures
technical logging automatically.

Set `Monitoring:LoggingExporter`, `Monitoring:MetricsExporter`, and
`Monitoring:TracingExporter` to `otlp` to send all three signals to your OpenTelemetry
Collector. Set `OTEL_EXPORTER_OTLP_ENDPOINT` to the Collector's reachable endpoint
and `OTEL_EXPORTER_OTLP_PROTOCOL` to `grpc` for a gRPC endpoint. Without an endpoint
override, the SDK defaults to `localhost:4317`. See the public
[OpenTelemetry .NET exporter guide](https://opentelemetry.io/docs/languages/dotnet/exporters/)
for OTLP configuration.

Replace `aws` with `otlp` and `console,aws` with `console,otlp` before upgrading.
The Collector owns AWS authentication and export destinations, not the application.
For local development without a Collector, use `console` or `none` per signal.

HTTP 5xx error records include the incoming JSON request payload, recursively redacted and
bounded (64 KiB by default); unsafe/oversized/non-JSON bodies have explicit omission metadata.

The logging repository also provides the separate, opt-in
`Simplic.OxS.Logging.EventLog.Extension` RabbitMQ publisher and customer event storage service.
Its README describes the public API and event retention.

## The Ox Schema and OxQL

Every service built on `Simplic.OxS.Server` publishes `GET /schema`, a document describing its
queryable entities, and runs the OxQL query engine. [`OX_SCHEMA.md`](OX_SCHEMA.md) is the
reference: the wire contract of the document, what a service declares, the
[configuration keys](OX_SCHEMA.md#4--configuration) (`OxSchema`, `OxQL`, `InternalHosts`,
`InternalApiVersions`, the internal api key) and
[what a service gets and has to do when it upgrades](OX_SCHEMA.md#5--upgrading-a-service-to-this-package-version).

The package describes its query and schema routes in every service's OpenAPI document and leaves
the document of the service's own controllers as it is; a service does nothing for it
([section 5.3](OX_SCHEMA.md#53-what-changes-in-the-services-swagger)).


## Using GraphQL in Simplic.OxS modules

To use GraphQL you need to update your Simplic.OxS.Server to  **1.0.8922.1222 or higher** and follow these 3 steps.

 Create a class called **Query** inside your Server projects. An example for **workshops** would be as following
 ```cs
public class Query
	{
		[HotChocolate.AspNetCore.Authorization.AuthorizeAttribute]
		[UseProjection]
		[UseFiltering]
		public async Task<IExecutable<Workshop>> GetWorkshops([Service] IWorkshopRepository workshopRepository)
		{
			return await workshopRepository.GetCollection();
		}
	}
```
In your Startup.cs inside the **Configure** method use following code snippet `services.UseGraphQL<Query>();`

 In your Startup.cs inside the **MapHubs** method use following statement `builder.MapGraphQL();`

Now you should be able to start your server and call ***/graphql** in your url.
Example would be `https://localhost:7276/graphql/` 

You can write now queries. 
Example : 

    query {
	  workshops {
		id
		createUserId
		kilometre
		plannedDate
		operatingHours
		vehicle {
		  id
		  matchCode
		}
		items{
		  workToDo
		  workDone
		  timeInMinutes
		  articles{
			id
		    name
			number
			quantity
		  }
		  tags{
			internalName
		  }
		}
	  }
	}

## Using GraphQL in Simplic.OxS modules with paging
To use paging in GraphQL you need to update your Simplic.OxS.Data to  **1.0.5423.417 or higher**, Simplic.OxS.Data.MongoDb to **1.0.4223.417 or higher** and Simplic.OxS.Server to **1.2.123.417 or higher**.

Update the method in the class **Query**, in which you want to use paging.
An example for using paging **workshops** would be as following
 ```cs
public class Query
	{
		[HotChocolate.AspNetCore.Authorization.AuthorizeAttribute]
		[UsePaging]
		[UseProjection]
		[UseFiltering]
		public async Task<IExecutable<Workshop>> GetWorkshops([Service] IWorkshopRepository workshopRepository)
		{
			return await workshopRepository.GetCollection();
		}
	}
```

Also you can use **UseOffsetPaging** instead of **UsePaging**.

It is important to keep the order.<br>**Paging -> Projection -> Filtering**

Now you can write a query with paging.

An example for cursor-based-paging:

	query GetWorkshops($firstVar: Int!, $lastVar: Int!, $statusVar: String!) {
  	  workshops(
    	first: $firstVar
    	last: $lastVar
    	where: { status: { number: { eq: $statusVar } } }
  	  ) {
    	nodes {
      	  id
      	  createUserId
      	  kilometre
      	  plannedDate
      	  operatingHours
      	  vehicle {
        	id
        	matchCode
      	  }
          items {
        	workToDo
        	workDone
        	timeInMinutes
        	articles {
          	  id
          	  name
          	  number
          	  quantity
        	}
        	tags {
          	  internalName
       		}
      	  }
      	  status {
            name
      	  }
        }
    	pageInfo {
      	  hasNextPage
      	  hasPreviousPage
		  startCursor
      	  endCursor
    	}
  	  }
	}

Also you can use UseOffsetPaging instead of UsePaging.

An example for offset paging:

	query GetWorkshops($skipVar: Int!, $takeVar: Int!, $statusVar: String!) {
  	  workshops(
    	skip: $skipVar
    	take: $takeVar
    	where: { status: { number: { eq: $statusVar } } }
  	  ) {
    	items {
      	  id
      	  createUserId
      	  kilometre
      	  plannedDate
      	  operatingHours
      	  vehicle {
        	id
        	matchCode
      	  }
          items {
        	workToDo
        	workDone
        	timeInMinutes
        	articles {
          	  id
          	  name
          	  number
          	  quantity
        	}
        	tags {
          	  internalName
       		}
      	  }
      	  status {
            name
      	  }
        }
    	pageInfo {
      	  hasNextPage
      	  hasPreviousPage
    	}
  	  }
	}


With a ? after a property you can define this property to nullable.
Banana Cake pop display a error but its still work.
It is important to use this in querys when something can be null.
