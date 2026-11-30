# Run a function when a file arrives

This is the flow most people build first: a file lands in a bucket, a function runs, and the result is
visible in the logs. It is described here so you know what to expect when the pieces exist.

> **Status.** S3, Lambda and CloudWatch Logs are not built yet. Nothing on this page works today.
> The [service guides](../parity/iam.md) show what is built; this page will become a tested guide when
> those services pass their checks.

## The flow

1. A client puts an object in a bucket (S3 `PutObject`).
2. The bucket sends an event notification for that object.
3. The engine invokes the function with the S3 event as its input (Lambda `Invoke`).
4. The function reads the object, does its work and writes log lines.
5. The log lines appear in CloudWatch Logs.

## Permissions it needs

- The function's execution role needs `s3:GetObject` on the bucket and permission to write logs.
- The bucket needs permission to invoke the function.

The [permissions simulator](../features/delivery.md) on the website lets you try policies like these.
It is a demonstration that runs in your browser and does not talk to the engine.

## Language runtimes

Lambda runtimes are planned as separate downloads that the build bundles. Which languages run first is
decided when Lambda is built.
