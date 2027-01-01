using System;
using System.Collections.Generic;
using System.Linq;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// The built-in icon packs (spec §3.3.3, C30): original, simplified 24×24 line glyphs authored for
    /// this app (MIT, like the app), named after the services they stand for. No vendor artwork is
    /// copied. Each body is a <c>&lt;g&gt;</c> with the shared stroke style and at most three paths,
    /// written exactly as <see cref="SvgSanitizer"/> (Icon profile) re-serializes it, so every body
    /// sanitizes to itself.
    /// </summary>
    internal static class BuiltInIconPacks
    {
        public const string ViewBox = "0 0 24 24";

        /// <summary>The fixed order of the built-in packs.</summary>
        public static readonly IReadOnlyList<string> PackOrder = new[] { "aws", "gcp", "azure", "k8s", "system" };

        /// <summary>Mermaid's built-in architecture icons an icon can fall back to (C3).</summary>
        public static readonly IReadOnlyList<string> ArchitectureFallbacks = new[] { "server", "database", "disk", "cloud", "internet" };

        private const string GroupOpen = "<g fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.75\" stroke-linecap=\"round\" stroke-linejoin=\"round\">";

        // Shared outlines (original geometry).
        private const string CylinderTop = "M5 6c0-1.7 3.1-3 7-3s7 1.3 7 3-3.1 3-7 3-7-1.3-7-3z";
        private const string CylinderSide = "M5 6v12c0 1.7 3.1 3 7 3s7-1.3 7-3V6";
        private const string Hexagon = "M12 2.5l8.5 4.9v9.2L12 21.5l-8.5-4.9V7.4z";
        private const string Shield = "M12 3l7 3v5c0 4.5-3 8.5-7 10-4-1.5-7-5.5-7-10V6z";
        private const string Globe = "M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18z";
        private const string Cloud = "M7 18h10a4 4 0 0 0 .6-8A6 6 0 0 0 6.2 9.2A4.5 4.5 0 0 0 7 18z";

        /// <summary>A body: the shared stroke group around up to three paths.</summary>
        internal static string Body(params string[] paths) =>
            GroupOpen + string.Concat(paths.Select(d => "<path d=\"" + d + "\" />")) + "</g>";

        private static IconDefinition I(string pack, string name, string title, IconCategory category, string fallback, string keywords, params string[] paths) =>
            new(pack, name, title, keywords.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
                category, ViewBox, Body(paths), fallback);

        private static readonly Lazy<IReadOnlyList<IconPack>> LazyPacks = new(Build);

        /// <summary>The five built-in packs in <see cref="PackOrder"/>.</summary>
        public static IReadOnlyList<IconPack> Packs => LazyPacks.Value;

        private static IReadOnlyList<IconPack> Build()
        {
            var aws = new List<IconDefinition>
            {
                I("aws", "ec2", "EC2", IconCategory.Compute, "server", "compute, vm, instance, virtual machine",
                    "M7 7h10v10H7z", "M10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4"),
                I("aws", "lambda", "Lambda", IconCategory.Serverless, "server", "function, serverless, faas",
                    "M5 4h3.5L17 20h2", "M6.5 20L11 11"),
                I("aws", "s3", "S3", IconCategory.Storage, "disk", "bucket, object storage, blob",
                    "M4 6c0-1.7 3.6-3 8-3s8 1.3 8 3-3.6 3-8 3-8-1.3-8-3z", "M4 6l2 13c.3 1.5 2.8 2.5 6 2.5s5.7-1 6-2.5L20 6"),
                I("aws", "rds", "RDS", IconCategory.Database, "database", "relational, sql, postgres, mysql",
                    CylinderTop, CylinderSide, "M5 12c0 1.7 3.1 3 7 3s7-1.3 7-3"),
                I("aws", "dynamodb", "DynamoDB", IconCategory.Database, "database", "nosql, key value, table",
                    CylinderTop, CylinderSide, "M13 10l-3 4h4l-3 4"),
                I("aws", "api-gateway", "API Gateway", IconCategory.Networking, "internet", "api, gateway, rest, http",
                    "M8 4H5v16h3", "M16 4h3v16h-3", "M9 12h6M13 9l3 3-3 3"),
                I("aws", "sqs", "SQS", IconCategory.Messaging, "server", "queue, messages, fifo",
                    "M3 8h18v8H3z", "M8 8v8M13 8v8M18 8v8"),
                I("aws", "sns", "SNS", IconCategory.Messaging, "server", "notification, pubsub, topic, broadcast",
                    "M10 12a2 2 0 1 0 4 0a2 2 0 1 0-4 0z", "M7.8 7.8a6 6 0 0 0 0 8.4M16.2 7.8a6 6 0 0 1 0 8.4", "M5 5a10 10 0 0 0 0 14M19 5a10 10 0 0 1 0 14"),
                I("aws", "cloudfront", "CloudFront", IconCategory.Networking, "internet", "cdn, edge, distribution",
                    Globe, "M3 12h18", "M12 3c2.5 2.6 3.8 5.6 3.8 9s-1.3 6.4-3.8 9c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3z"),
                I("aws", "ecs", "ECS", IconCategory.Container, "server", "containers, docker, tasks",
                    "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z"),
                I("aws", "eks", "EKS", IconCategory.Orchestration, "server", "kubernetes, cluster, k8s",
                    Hexagon, "M9.5 8v8M14.5 8l-5 4 5 4"),
                I("aws", "vpc", "VPC", IconCategory.Networking, "cloud", "network, private, subnet",
                    Cloud, "M9.5 12.5h5v3.5h-5z"),
                I("aws", "iam", "IAM", IconCategory.Security, "server", "identity, access, roles, permissions",
                    Shield, "M12 8.5a2 2 0 1 0 0 4a2 2 0 1 0 0-4z", "M8.5 16.5c.8-1.6 2-2.5 3.5-2.5s2.7.9 3.5 2.5"),
                I("aws", "cloudwatch", "CloudWatch", IconCategory.Observability, "server", "monitoring, metrics, logs, alarms",
                    "M3 12s3.5-6 9-6 9 6 9 6-3.5 6-9 6-9-6-9-6z", "M12 9.5a2.5 2.5 0 1 0 0 5a2.5 2.5 0 1 0 0-5z")
            };

            var gcp = new List<IconDefinition>
            {
                I("gcp", "compute-engine", "Compute Engine", IconCategory.Compute, "server", "vm, compute, instance",
                    "M5 5h14v14H5z", "M9 9h6v6H9z", "M9 2v3M15 2v3M9 19v3M15 19v3M2 9h3M2 15h3M19 9h3M19 15h3"),
                I("gcp", "cloud-run", "Cloud Run", IconCategory.Serverless, "server", "containers, serverless, run",
                    "M5 5l7 7-7 7", "M12 5l7 7-7 7"),
                I("gcp", "cloud-storage", "Cloud Storage", IconCategory.Storage, "disk", "bucket, object storage, gcs",
                    "M3 5h18v5H3zM3 14h18v5H3z", "M7 7.5h.01M7 16.5h.01"),
                I("gcp", "cloud-sql", "Cloud SQL", IconCategory.Database, "database", "sql, relational, postgres, mysql",
                    CylinderTop, CylinderSide, "M9 13h6M9 16h4"),
                I("gcp", "bigquery", "BigQuery", IconCategory.Analytics, "database", "warehouse, analytics, sql",
                    "M10.5 3.5a7 7 0 1 0 0 14a7 7 0 1 0 0-14z", "M15.5 15.5L21 21", "M8 13v-2M10.5 13V8.5M13 13v-3.5"),
                I("gcp", "pubsub", "Pub/Sub", IconCategory.Messaging, "server", "messaging, topic, events",
                    "M10 12a2 2 0 1 0 4 0a2 2 0 1 0-4 0z", "M3 5a2 2 0 1 0 4 0a2 2 0 1 0-4 0zM17 5a2 2 0 1 0 4 0a2 2 0 1 0-4 0zM10 20a2 2 0 1 0 4 0a2 2 0 1 0-4 0z", "M6.5 6.5l4 4M17.5 6.5l-4 4M12 14v4"),
                I("gcp", "gke", "GKE", IconCategory.Orchestration, "server", "kubernetes, cluster, k8s",
                    Hexagon, "M12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6z", "M12 5.5V9M12 15v3.5M6.4 8.8l3 1.7M14.6 13.5l3 1.7M6.4 15.2l3-1.7M14.6 10.5l3-1.7"),
                I("gcp", "cloud-functions", "Cloud Functions", IconCategory.Serverless, "server", "function, serverless, faas",
                    "M8 4c-2 0-2 2-2 4s-2 4-2 4 2 0 2 4 0 4 2 4", "M16 4c2 0 2 2 2 4s2 4 2 4-2 0-2 4 0 4-2 4", "M10 12h4"),
                I("gcp", "cloud-cdn", "Cloud CDN", IconCategory.Networking, "internet", "cdn, edge, cache",
                    "M12 4a8 8 0 1 0 0 16a8 8 0 1 0 0-16z", "M4 12h16M12 4v16", "M12 4c2 2.2 3 4.9 3 8s-1 5.8-3 8M12 4c-2 2.2-3 4.9-3 8s1 5.8 3 8")
            };

            var azure = new List<IconDefinition>
            {
                I("azure", "app-service", "App Service", IconCategory.Compute, "server", "web app, hosting, paas",
                    "M3 5h18v14H3z", "M3 9h18", "M8 14l2 2 4-4"),
                I("azure", "functions", "Functions", IconCategory.Serverless, "server", "function, serverless, faas",
                    "M7 5L3 12l4 7", "M17 5l4 7-4 7", "M13 6l-3 6h4l-3 6"),
                I("azure", "blob-storage", "Blob Storage", IconCategory.Storage, "disk", "blob, object storage, container",
                    "M4 7h16v12H4z", "M4 7l2-3h12l2 3", "M8 11h2M8 15h2M12 11h4M12 15h4"),
                I("azure", "cosmos-db", "Cosmos DB", IconCategory.Database, "database", "nosql, document, globally distributed",
                    "M12 7a5 5 0 1 0 0 10a5 5 0 1 0 0-10z", "M4.2 15.5c-1.6 2.3-1.8 4 .2 4.3 2.7.4 8.2-2.2 12.2-5.8 4-3.6 5.8-7.3 3-7.8-1.2-.2-3 .3-5 1.3"),
                I("azure", "aks", "AKS", IconCategory.Orchestration, "server", "kubernetes, cluster, k8s",
                    "M12 3l4 2.3v4.6L12 12 8 9.9V5.3z", "M7 12.5l4 2.3v4.6L7 21.7 3 19.4v-4.6zM17 12.5l4 2.3v4.6l-4 2.3-4-2.3v-4.6z"),
                I("azure", "service-bus", "Service Bus", IconCategory.Messaging, "server", "queue, topic, messaging",
                    "M3 7h18M3 17h18", "M6 12h12", "M15 9l3 3-3 3"),
                I("azure", "key-vault", "Key Vault", IconCategory.Security, "server", "secrets, keys, certificates",
                    "M7.5 10.5a3.5 3.5 0 1 0 0 7a3.5 3.5 0 1 0 0-7z", "M10.5 12.5L20 3", "M16 7l2.5 2.5M18.5 4.5L21 7")
            };

            var k8s = new List<IconDefinition>
            {
                I("k8s", "pod", "Pod", IconCategory.Container, "server", "container, workload, pods",
                    "M12 3l8 4.5v9L12 21l-8-4.5v-9z", "M4 7.5l8 4.5 8-4.5", "M12 12v9"),
                I("k8s", "deployment", "Deployment", IconCategory.Orchestration, "server", "replicas, rollout, workload",
                    "M12 3l9 5-9 5-9-5z", "M3 12l9 5 9-5", "M3 16l9 5 9-5"),
                I("k8s", "service", "Service", IconCategory.Networking, "server", "svc, endpoint, load balancing",
                    "M9 2h6v5H9z", "M12 7v4M5 16v-3h14v3M12 11v5", "M3 18a2 2 0 1 0 4 0a2 2 0 1 0-4 0zM10 18a2 2 0 1 0 4 0a2 2 0 1 0-4 0zM17 18a2 2 0 1 0 4 0a2 2 0 1 0-4 0z"),
                I("k8s", "ingress", "Ingress", IconCategory.Networking, "internet", "routing, http, entry",
                    "M3 12h10", "M9 8l4 4-4 4", "M15 4h5v16h-5"),
                I("k8s", "configmap", "ConfigMap", IconCategory.Generic, "disk", "config, settings, environment",
                    "M6 3h9l4 4v14H6z", "M15 3v4h4", "M9 12h7M9 16h7"),
                I("k8s", "secret", "Secret", IconCategory.Security, "server", "credentials, password, lock",
                    "M6 11h12v10H6z", "M8.5 11V7.5a3.5 3.5 0 0 1 7 0V11", "M12 15v2"),
                I("k8s", "statefulset", "StatefulSet", IconCategory.Database, "database", "stateful, volumes, ordered",
                    "M4 5h16v4H4zM4 10h16v4H4zM4 15h16v4H4z", "M7 7h.01M7 12h.01M7 17h.01"),
                I("k8s", "cronjob", "CronJob", IconCategory.Generic, "server", "schedule, job, timer",
                    Globe, "M12 7v5l3 2"),
                I("k8s", "namespace", "Namespace", IconCategory.Generic, "cloud", "scope, tenant, boundary",
                    "M8 4H4v4M16 4h4v4M8 20H4v-4M16 20h4v-4", "M9 12h6")
            };

            var system = new List<IconDefinition>
            {
                I("system", "client", "Client", IconCategory.Client, "internet", "desktop, app, computer",
                    "M3 4h18v12H3z", "M8 20h8M12 16v4"),
                I("system", "browser", "Browser", IconCategory.Client, "internet", "web, frontend, spa",
                    "M3 4h18v16H3z", "M3 9h18", "M6 6.5h.01M9 6.5h.01"),
                I("system", "mobile", "Mobile", IconCategory.Client, "internet", "phone, ios, android, app",
                    "M7 2h10v20H7z", "M11 18h2"),
                I("system", "load-balancer", "Load Balancer", IconCategory.Networking, "internet", "lb, traffic, balancing, proxy",
                    "M12 3v6", "M12 9L5 15M12 9l7 6M12 9v6", "M3 15h4v5H3zM10 15h4v5h-4zM17 15h4v5h-4z"),
                I("system", "cache", "Cache", IconCategory.Storage, "disk", "redis, memcached, fast",
                    "M4 4h16v16H4z", "M13 7l-4 6h5l-3 5"),
                I("system", "queue", "Queue", IconCategory.Messaging, "server", "messages, broker, async",
                    "M3 7h4v10H3zM10 7h4v10h-4z", "M17 12h4M19 10l2 2-2 2"),
                I("system", "database", "Database", IconCategory.Database, "database", "db, sql, storage, data",
                    "M5 5c0-1.4 3.1-2.5 7-2.5s7 1.1 7 2.5-3.1 2.5-7 2.5S5 6.4 5 5z", "M5 5v14c0 1.4 3.1 2.5 7 2.5s7-1.1 7-2.5V5",
                    "M5 10c0 1.4 3.1 2.5 7 2.5s7-1.1 7-2.5M5 14.5c0 1.4 3.1 2.5 7 2.5s7-1.1 7-2.5"),
                I("system", "auth", "Auth", IconCategory.Security, "server", "login, identity, oauth, sso",
                    Shield, "M9 12l2 2 4-4"),
                I("system", "monitoring", "Monitoring", IconCategory.Observability, "server", "metrics, health, pulse, alerts",
                    "M3 12h4l2-6 4 12 2-6h6"),
                I("system", "cdn", "CDN", IconCategory.Networking, "internet", "edge, cache, content delivery",
                    Globe, "M3.5 9h17M3.5 15h17", "M12 3v18"),
                I("system", "server", "Server", IconCategory.Compute, "server", "backend, host, machine",
                    "M4 4h16v6H4zM4 14h16v6H4z", "M8 7h.01M8 17h.01"),
                I("system", "user", "User", IconCategory.Client, "internet", "person, actor, customer",
                    "M12 4a4 4 0 1 0 0 8a4 4 0 1 0 0-8z", "M4 21c1.2-4 4.3-6 8-6s6.8 2 8 6")
            };

            return new[]
            {
                new IconPack("aws", "AWS", IconPackKind.BuiltIn, aws, AwsMacros(), null),
                new IconPack("gcp", "GCP", IconPackKind.BuiltIn, gcp, GcpMacros(), null),
                new IconPack("azure", "Azure", IconPackKind.BuiltIn, azure, AzureMacros(), null),
                new IconPack("k8s", "Kubernetes", IconPackKind.BuiltIn, k8s, K8sMacros(), null),
                new IconPack("system", "System", IconPackKind.BuiltIn, system, SystemMacros(), null)
            };
        }

        private static IconMacro M(string pack, string name, string title, string description, string template, params string[] placeholders) =>
            new(pack, name, title, description, "flowchart", template, placeholders);

        private static IReadOnlyList<IconMacro> SystemMacros() => new[]
        {
            M("system", "three-tier-web", "Three-tier web app", "Browser, load balancer, app server and database.",
                "flowchart LR\n" +
                "    web[\"${client}\"] --> lb[\"${balancer}\"] --> app[\"${app}\"] --> db[(\"${database}\")]\n" +
                "    %% @icon web system:browser\n" +
                "    %% @icon lb system:load-balancer\n" +
                "    %% @icon app system:server\n" +
                "    %% @icon db system:database",
                "client", "balancer", "app", "database")
        };

        private static IReadOnlyList<IconMacro> AwsMacros() => new[]
        {
            M("aws", "serverless-api", "Serverless API", "API Gateway in front of a Lambda function backed by DynamoDB.",
                "flowchart LR\n" +
                "    api[\"${api}\"] --> fn[\"${function}\"] --> table[(\"${table}\")]\n" +
                "    %% @icon api aws:api-gateway\n" +
                "    %% @icon fn aws:lambda\n" +
                "    %% @icon table aws:dynamodb",
                "api", "function", "table"),
            M("aws", "event-pipeline", "Event pipeline", "S3 uploads fan out through SNS to an SQS queue and a Lambda worker.",
                "flowchart LR\n" +
                "    bucket[\"${source}\"] --> topic[\"${topic}\"] --> queue[\"${queue}\"] --> worker[\"${worker}\"]\n" +
                "    %% @icon bucket aws:s3\n" +
                "    %% @icon topic aws:sns\n" +
                "    %% @icon queue aws:sqs\n" +
                "    %% @icon worker aws:lambda",
                "source", "topic", "queue", "worker")
        };

        private static IReadOnlyList<IconMacro> GcpMacros() => new[]
        {
            M("gcp", "cloud-run-service", "Cloud Run service", "A Cloud Run service behind Cloud CDN using Cloud SQL.",
                "flowchart LR\n" +
                "    cdn[\"${cdn}\"] --> svc[\"${service}\"] --> sql[(\"${database}\")]\n" +
                "    %% @icon cdn gcp:cloud-cdn\n" +
                "    %% @icon svc gcp:cloud-run\n" +
                "    %% @icon sql gcp:cloud-sql",
                "cdn", "service", "database")
        };

        private static IReadOnlyList<IconMacro> AzureMacros() => new[]
        {
            M("azure", "web-app-with-db", "Web app with database", "App Service reading secrets from Key Vault and data from Cosmos DB.",
                "flowchart LR\n" +
                "    app[\"${app}\"] --> db[(\"${database}\")]\n" +
                "    app --> vault[\"${vault}\"]\n" +
                "    %% @icon app azure:app-service\n" +
                "    %% @icon db azure:cosmos-db\n" +
                "    %% @icon vault azure:key-vault",
                "app", "database", "vault")
        };

        private static IReadOnlyList<IconMacro> K8sMacros() => new[]
        {
            M("k8s", "deployment-service-ingress", "Deployment, Service and Ingress", "An Ingress routing to a Service in front of a Deployment's pods.",
                "flowchart LR\n" +
                "    ing[\"${ingress}\"] --> svc[\"${service}\"] --> dep[\"${deployment}\"]\n" +
                "    dep --> pod1[\"${pod}\"]\n" +
                "    %% @icon ing k8s:ingress\n" +
                "    %% @icon svc k8s:service\n" +
                "    %% @icon dep k8s:deployment\n" +
                "    %% @icon pod1 k8s:pod",
                "ingress", "service", "deployment", "pod")
        };
    }
}
