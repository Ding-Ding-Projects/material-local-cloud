# Postman collections

One collection per service plus a master collection, generated from `scripts/postman-services.json` by
`node scripts/make-postman.mjs`. Requests use AWS Signature Version 4 with these collection variables:
`endpoint`, `region`, `accessKeyId` and `secretAccessKey`. They are empty in the files. Fill them from
`mlc env`; never save real keys into a collection.

Operations listed in a collection are examples of the request shape. Whether the engine implements an
operation is shown in `docs/parity`.
