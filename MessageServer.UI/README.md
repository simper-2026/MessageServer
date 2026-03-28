# MessageServer

Minimal ASP.NET Core API that stores encrypted message blobs for students in an intro cryptography class. Every request must be signed by a client that holds a private key matching one of the approved public keys configured on the server.

## Run locally

```powershell
dotnet run
```

The API listens on the development port shown by `dotnet run`.

## Run with Docker

```powershell
docker compose up --build
```

The container exposes the API on `http://localhost:8080`.
Message data is persisted in a Docker volume mounted at `/app/App_Data`.
Approved public keys can be copied into `MessageServer/KeyStore`, which is bind-mounted into the container at `/app/KeyStore`.

## Endpoints

- `GET /`
- `GET /health`
- `POST /messages`
- `GET /messages`
- `POST /messages/download`

## Request signing

Every request must include these headers:

- `X-Key-Id`
- `X-Timestamp`
- `X-Signature`

The server looks up `X-Key-Id` in `RequestSigning:Keys` and in the mounted key directory, then verifies `X-Signature` with the matching public key. Supported key algorithms are `RSA` and `ECDSA`.

The canonical string to sign is:

```text
HTTP_METHOD
PATH_AND_QUERY
X_TIMESTAMP
BASE64(SHA256(REQUEST_BODY_BYTES))
```

Rules:

- `HTTP_METHOD` is uppercase, for example `GET` or `POST`
- `PATH_AND_QUERY` is the exact request path plus query string, for example `/messages?sender=alice`
- `X_TIMESTAMP` should be an ISO-8601 UTC timestamp
- For requests without a body, sign the SHA-256 hash of the empty byte array
- `X-Signature` is the base64-encoded signature bytes

Example configuration:

```json
"RequestSigning": {
  "AllowedClockSkewSeconds": 300,
  "Keys": [
    {
      "KeyId": "team-a",
      "Algorithm": "RSA",
      "PublicKeyPem": "-----BEGIN PUBLIC KEY-----\n...\n-----END PUBLIC KEY-----"
    }
  ]
}
```

## Public key directory

You can approve keys without editing `appsettings.json` by copying PEM public keys into `MessageServer/KeyStore`.

File name format:

- `<keyId>.rsa.pem`
- `<keyId>.ecdsa.pem`

Examples:

- `team-a.rsa.pem`
- `student-17.ecdsa.pem`

The file contents must be a standard PEM public key:

```pem
-----BEGIN PUBLIC KEY-----
...
-----END PUBLIC KEY-----
```

On startup, the server defaults to:

- `/app/KeyStore` for public key files
- `App_Data/approved-keys.json` for the generated snapshot of all approved keys

Keys found in the directory override configured keys with the same `KeyId`.

If no approved keys are configured, the server rejects every request with `401 Unauthorized`.

## Message format

Messages are stored as metadata plus a base64-encoded encrypted blob. There is no recipient field; this is a shared message pool protected by signed requests.

### Add a message

`POST /messages`

```json
{
  "sender": "student-a",
  "payloadBase64": "SGVsbG8sIHRoaXMgaXMgYW4gZW5jcnlwdGVkIGJsb2I=",
  "fileName": "ciphertext.bin",
  "contentType": "application/octet-stream"
}
```

### List messages

`GET /messages`

Optional query parameters:

- `sender`

This returns metadata only, not the blob contents.

### Download one or more messages

`POST /messages/download`

Download a single message by id:

```json
{
  "ids": [
    "00000000-0000-0000-0000-000000000000"
  ]
}
```

Download all messages:

```json
{}
```

Download a specific set by id:

```json
{
  "ids": [
    "00000000-0000-0000-0000-000000000000",
    "11111111-1111-1111-1111-111111111111"
  ]
}
```

## Storage

Messages are persisted in `App_Data/messages.json` inside the application directory.
