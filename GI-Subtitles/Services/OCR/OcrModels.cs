using System;
using GI_Subtitles.Core.Cache;
using PaddleOCRSharp;

namespace GI_Subtitles.Services.OCR
{
    // Live OCR, option recognition and video can still be using an engine
    // when the language changes. Keep at most one instance per recognizer,
    // along with the image results produced by that recognizer only.
    internal sealed class OcrModels : IDisposable
    {
        internal sealed class Model
        {
            internal PaddleOCREngine Engine { get; }
            internal LRUCache<string, string> Subtitles { get; } = new LRUCache<string, string>(30);
            internal LRUCache<string, string> Regions { get; } = new LRUCache<string, string>(30);

            internal Model(PaddleOCREngine engine) { Engine = engine; }
        }

        private readonly Func<string, PaddleOCREngine> _load;
        private readonly Model[] _models = new Model[2];
        private bool _disposed;

        internal OcrModels(Func<string, PaddleOCREngine> load) { _load = load; }

        internal Model Get(string input)
        {
            lock (_models)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(OcrModels));
                int index = input == "JP" ? 1 : 0;
                return _models[index] ??= new Model(_load(input));
            }
        }

        public void Dispose()
        {
            lock (_models)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (var model in _models) model?.Engine.Dispose();
            }
        }
    }
}
