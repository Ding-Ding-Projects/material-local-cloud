# Service pages: S3 and Topology

## S3

The page speaks the engine's REST interface (`S3Ops`). When the engine has no S3 service the engine answers
`NotImplemented` and every table shows that as a clear message; nothing is faked.

- **Buckets.** Create wizard (name rules, region, versioning, block public access, tags, review), empty (two-key
  confirmation), delete, copy ARN, summary with versioning and public access state.
- **Objects.** Folder navigation with a breadcrumb trail, filter, sort, paging with continuation tokens. Upload
  files or a folder, or drop files on the page; large files go up in parts with a progress bar for each file.
  Create folder, download one or many (folders keep their structure), delete (a folder removes everything
  below it), copy S3 URI or URL, preview of text and images, metadata, object tags.
- **Versions.** Every version and delete marker with a key prefix filter, restore an old version, permanent
  delete.
- **Properties.** Versioning, bucket tags, static website, event notifications to a queue, topic or function.
- **Permissions.** Block public access, bucket policy editor with templates, cross-origin rules.
- **Management.** Lifecycle rules (expire objects, expire old versions, stop unfinished uploads), turn on and off.

## Topology

A map of every resource the engine holds, one column per service, with the relations between them: dead-letter
queues, encryption keys, bucket notifications, log subscriptions, policy attachments, group membership and
instance profiles. Destinations outside the engine appear as external nodes. Select a node for its details and
related resources; filter services; zoom. A ring flashes around the resources of a service whenever the engine
handles a request for it (read from the control channel; the console's own reads are ignored). The same
relations are listed in a table for reading and filtering.

## Checks

`S3Checks` needs an engine that has S3. Set `MLC_ENGINE` to its `mlc-engine.exe`; with an engine without S3 the
suite checks the `NotImplemented` message and says that the live checks were not run. `TopologyChecks` builds
resources in several services and checks nodes, relations, layout and the permission-denied case.

## Not built

- S3: no access control lists, replication, inventory or object lock pages; no presigned URL tool.
- Topology: the pulse is per service, not per resource, because the request log does not name the resource.
