# CL.Zwave

> **Early development.** Not published yet. See [PLAN.md](PLAN.md) for the roadmap.

A Z-Wave controller host for CodeLogic 5 applications: talks to a Z-Wave USB stick over the Serial API and
supports Security S2. No third-party Z-Wave code: the serial port is `System.IO.Ports`, AES and AES-CCM come
from .NET, and AES-CMAC, CTR_DRBG and X25519 are implemented in the library.

## What works today

- **Framing:** `SerialFrameParser` cuts the byte stream into data frames and ACK/NAK/CAN, and `SerialMessage`
  parses and serializes data frames with their checksum.
- **S2 crypto:** `AesCmac`, `CtrDrbg`, `S2Kdf` (network keys, temporary keys, nonce PRK and MEI), `X25519` and
  `S2Ccm`.

```csharp
var parser = new SerialFrameParser();
foreach (var frame in parser.Push(bytesFromPort))
{
    if (frame.Kind == SerialFrameKind.Data)
    {
        var message = SerialMessage.Parse(frame.Bytes.Span);
        // message.IsFailure → bad checksum: answer NAK
    }
}

var keys = S2Kdf.DeriveNetworkKeys(networkKey);   // KeyCcm, KeyMpan, PersonalizationString
```

## Credits

The protocol logic is ported from [zwave-js](https://github.com/zwave-js/zwave-js) (MIT,
Copyright © 2018-2024 AlCalzone). Types ported from it name their source file in their XML docs.
