# Connect an SDK

Every official AWS SDK accepts an endpoint override. Point it at the local engine and give it the
keys that `mlc env` prints. The engine never contacts AWS.

## Read the settings

```powershell
mlc env --shell bash
```

## Python

```python
import boto3

client = boto3.client(
    "sts",
    endpoint_url="http://127.0.0.1:4566",
    region_name="us-east-1",
    aws_access_key_id="<from mlc env>",
    aws_secret_access_key="<from mlc env>",
)
print(client.get_caller_identity()["Account"])
```

## JavaScript

```javascript
import { STSClient, GetCallerIdentityCommand } from "@aws-sdk/client-sts";

const client = new STSClient({
  endpoint: "http://127.0.0.1:4566",
  region: "us-east-1",
  credentials: { accessKeyId: "<from mlc env>", secretAccessKey: "<from mlc env>" },
});
console.log((await client.send(new GetCallerIdentityCommand({}))).Account);
```

## .NET

```csharp
var config = new AmazonSecurityTokenServiceConfig { ServiceURL = "http://127.0.0.1:4566" };
using var client = new AmazonSecurityTokenServiceClient("<from mlc env>", "<from mlc env>", config);
Console.WriteLine((await client.GetCallerIdentityAsync(new())).Account);
```

## Notes

- Newer SDKs read `AWS_ENDPOINT_URL` themselves, so the environment from `mlc env` is often enough.
- Never put the engine's keys in source control. They belong to your PC only, but the habit matters.
- These snippets are examples. They were written to match the SDK interfaces and are not run by the
  documentation build.
