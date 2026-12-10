---
name: monica-application-deployment
description: Containerize a Monica application, deploy combined or split roles to Kubernetes with Helm, deliver Kafka topics, publish immutable releases in CI, or upgrade online and air-gapped sites.
---

# Monica Application Deployment

Use `$monica-application` and the adopting repository's application specification for the host, known roles, database and runtime choices. Use the site's runbook for its Kubernetes context, namespace, release name, registry access and upgrade window.

A release includes a versioned application chart and the images identified by its embedded digests. A site owns one values file with its deployment scope, role placement, infrastructure addresses and Secret references. An operator selects a release version and can render the candidate resources locally. A routine upgrade of an existing site uses those same inputs with Helm.

| Task | Read |
| --- | --- |
| Deploy a host to Kubernetes or change where a role runs | [Role placement](references/00-deployment-model-and-roles.md) and [Kubernetes and Helm](references/02-kubernetes-and-helm.md) |
| Build containers and set up CI or release packaging | [Container and chart artifacts](references/01-containers-and-artifacts.md) and [CI and site upgrades](references/04-ci-cd-and-site-upgrades.md) |
| Upgrade an existing site or transport a release offline | [CI and site upgrades](references/04-ci-cd-and-site-upgrades.md) |
| Ship a database change, run a migration Job or assess application rollback | [Database migration delivery](references/03-database-migration-delivery.md) |
| Declare, create, reconcile or retire Kafka topics | [Kafka topic delivery](references/05-kafka-topic-delivery.md) |

Copy the [chart entrypoint](assets/helm-chart/Chart.yaml) and its containing directory into the product's deployment sources. Use the [host Dockerfile](assets/docker/Host.dockerfile) with the Linux publish output. The combined and split values examples exercise the same Ordering reference executable. Make the product's port, entrypoint, probes and writable storage match the chosen host. Keep build platform credentials, actual site values and production migration decisions with their respective owners.
