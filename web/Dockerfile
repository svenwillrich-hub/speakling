# Stufe 1: Modell holen (rund 660 MB, feste Fassung, bleibt im Cache)
FROM python:3.13-slim AS modell
RUN pip install --no-cache-dir huggingface_hub==2.8.0
RUN python -c "from huggingface_hub import snapshot_download as d; d('istupakov/parakeet-tdt-0.6b-v3-onnx', revision='14bad591109f9512ad41f964d38c55b3c5d4a67e', local_dir='/m', allow_patterns=['config.json','vocab.txt','*.int8.onnx'])" && rm -rf /m/.cache
# Unterscheidet Stimmen in der Mitschrift (26 MB)
RUN python -c "from huggingface_hub import hf_hub_download as d; d('Wespeaker/wespeaker-voxceleb-resnet34-LM', 'voxceleb_resnet34_LM.onnx', revision='f0c48c298fd835726c27956a5d617bad7115627e', local_dir='/s')" && mv /s/voxceleb_resnet34_LM.onnx /stimmen.onnx

FROM python:3.13-slim AS basis
WORKDIR /srv
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1
# Rechtschreibprüfung fürs Wörterbuch (terms.py)
RUN apt-get update && apt-get install -y --no-install-recommends libhunspell-1.7-0 hunspell-de-de hunspell-de-ch hunspell-en-us && rm -rf /var/lib/apt/lists/*
COPY requirements.txt ./
RUN pip install --no-cache-dir -r requirements.txt

# Stufe 2: Tests. Schlägt einer fehl, entsteht kein Image.
FROM basis AS test
COPY requirements-dev.txt ./
RUN pip install --no-cache-dir -r requirements-dev.txt
COPY app app
COPY tests tests
RUN python -m pytest -q -p no:cacheprovider && touch /ok

# Stufe 3: Betrieb
FROM basis
COPY --from=modell /m /models/parakeet-v3
COPY --from=modell /stimmen.onnx /models/stimmen.onnx
COPY --from=test /ok /tmp/ok
COPY app app
ARG VERSION=lokal
ENV VERSION=$VERSION HF_HUB_OFFLINE=1
RUN mkdir /data && chown nobody:nogroup /data
VOLUME /data
USER nobody
EXPOSE 8000
HEALTHCHECK --interval=10s --timeout=4s --start-period=60s CMD python -c "import urllib.request as u; u.urlopen('http://127.0.0.1:8000/api/health', timeout=3)"
CMD ["uvicorn", "app.main:app", "--host", "0.0.0.0", "--port", "8000", "--proxy-headers", "--forwarded-allow-ips", "*", "--no-access-log"]
