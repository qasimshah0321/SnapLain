# Third-party notices

SnapLain's own code is under the MIT license (see `LICENSE`). It includes the following third-party work.

## Microsoft Edge WebView2 SDK

- Package: `Microsoft.Web.WebView2` from NuGet (`Microsoft.Web.WebView2.*.dll`, `WebView2Loader.dll`)
- Used for: showing the meeting page (Daily's call page) in the Edge engine that comes with Windows
- License: BSD 3-Clause, Copyright (C) Microsoft Corporation, https://www.nuget.org/packages/Microsoft.Web.WebView2/

## daily-js

- Package: `@daily-co/daily-js` 0.94.0 from npm (`Meetings/Web/daily.js`, licence in `Meetings/Web/daily-js-LICENSE.txt`)
- Used for: showing Daily's call (cameras, screen sharing, chat, people) in the meeting window, in SnapLain's colours
- License: BSD 2-Clause, Copyright (c) Daily

## System.Security.Cryptography.ProtectedData

- Package: `System.Security.Cryptography.ProtectedData` 8.0.0 from NuGet
- Used for: keeping the meeting API key encrypted for your Windows account
- License: MIT, Copyright (c) .NET Foundation and Contributors

## System.Speech

- Package: `System.Speech` 8.0.0 from NuGet (`System.Speech.dll`, installed next to `SnapLain.exe`)
- Used for: captions in the video editor, through the speech recognition built into Windows
- Source: Microsoft, https://github.com/dotnet/runtime
- License: MIT, Copyright (c) .NET Foundation and Contributors

## MediaPipe Selfie Segmentation model

- File: `src/SnapLain/Assets/Models/selfie_segmentation.onnx` (built into `SnapLain.dll`)
- Used for: finding the person in the camera picture, to blur or replace the background in screen recordings
- Source: Google MediaPipe Selfie Segmentation, in the ONNX conversion published at
  https://huggingface.co/onnx-community/mediapipe_selfie_segmentation (`onnx/model.onnx`)
- License: Apache License 2.0, https://www.apache.org/licenses/LICENSE-2.0
- Modification: the file's ONNX IR version field was changed from 10 to 9 so that the Windows ML runtime
  built into Windows can load it. The model's graph and weights are unchanged.

Copyright Google LLC. Licensed under the Apache License, Version 2.0 (the "License"); you may not use this
file except in compliance with the License. Unless required by applicable law or agreed to in writing,
software distributed under the License is distributed on an "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS
OF ANY KIND, either express or implied. See the License for the specific language governing permissions and
limitations under the License.
