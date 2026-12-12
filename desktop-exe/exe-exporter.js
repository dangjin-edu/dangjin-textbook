// Browser-side portable USB .exe (.zip) builder.
// Packages the live textbook state, PDF bytes, QR links, and offline web assets
// as a PE-overlay ZIP appended to launcher-stub.exe, then wraps it in a .zip download.

const textEncoder = new TextEncoder();

const CRC_TABLE = (() => {
  const table = new Uint32Array(256);
  for (let i = 0; i < 256; i += 1) {
    let c = i;
    for (let k = 0; k < 8; k += 1) {
      c = (c & 1) !== 0 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
    }
    table[i] = c >>> 0;
  }
  return table;
})();

function crc32Chunks(chunks) {
  let crc = 0xffffffff;
  for (let cIdx = 0; cIdx < chunks.length; cIdx += 1) {
    const buf = chunks[cIdx];
    for (let i = 0; i < buf.length; i += 1) {
      crc = CRC_TABLE[(crc ^ buf[i]) & 0xff] ^ (crc >>> 8);
    }
  }
  return (crc ^ 0xffffffff) >>> 0;
}

function getDosDateTime(now = new Date()) {
  const year = Math.max(1980, now.getFullYear());
  const dosTime =
    ((now.getHours() & 0x1f) << 11) |
    ((now.getMinutes() & 0x3f) << 5) |
    ((now.getSeconds() >> 1) & 0x1f);
  const dosDate =
    (((year - 1980) & 0x7f) << 9) |
    (((now.getMonth() + 1) & 0x0f) << 5) |
    (now.getDate() & 0x1f);
  return { dosTime, dosDate };
}

function buildZipChunks(entries) {
  const { dosTime, dosDate } = getDosDateTime();
  const outChunks = [];
  const centralRecords = [];
  let offset = 0;

  for (let i = 0; i < entries.length; i += 1) {
    const entry = entries[i];
    const nameBytes = textEncoder.encode(entry.name);
    let dataSize = 0;
    for (let c = 0; c < entry.chunks.length; c += 1) {
      dataSize += entry.chunks[c].byteLength;
    }
    const crc = crc32Chunks(entry.chunks);

    // Local File Header (30 bytes + filename)
    const lfh = new Uint8Array(30 + nameBytes.length);
    const lv = new DataView(lfh.buffer);
    lv.setUint32(0, 0x04034b50, true); // signature
    lv.setUint16(4, 20, true); // version needed (2.0)
    lv.setUint16(6, 0x0800, true); // UTF-8 filename flag
    lv.setUint16(8, 0, true); // compression method: Store (0)
    lv.setUint16(10, dosTime, true);
    lv.setUint16(12, dosDate, true);
    lv.setUint32(14, crc, true);
    lv.setUint32(18, dataSize >>> 0, true);
    lv.setUint32(22, dataSize >>> 0, true);
    lv.setUint16(26, nameBytes.length, true);
    lv.setUint16(28, 0, true); // extra field length
    lfh.set(nameBytes, 30);

    outChunks.push(lfh);
    for (let c = 0; c < entry.chunks.length; c += 1) {
      if (entry.chunks[c].byteLength > 0) {
        outChunks.push(entry.chunks[c]);
      }
    }

    // Central Directory File Header (46 bytes + filename)
    const cdh = new Uint8Array(46 + nameBytes.length);
    const cv = new DataView(cdh.buffer);
    cv.setUint32(0, 0x02014b50, true); // signature
    cv.setUint16(4, 20, true); // version made by
    cv.setUint16(6, 20, true); // version needed
    cv.setUint16(8, 0x0800, true); // UTF-8 filename flag
    cv.setUint16(10, 0, true); // compression method: Store (0)
    cv.setUint16(12, dosTime, true);
    cv.setUint16(14, dosDate, true);
    cv.setUint32(16, crc, true);
    cv.setUint32(20, dataSize >>> 0, true);
    cv.setUint32(24, dataSize >>> 0, true);
    cv.setUint16(28, nameBytes.length, true);
    cv.setUint16(30, 0, true); // extra length
    cv.setUint16(32, 0, true); // comment length
    cv.setUint16(34, 0, true); // disk number start
    cv.setUint16(36, 0, true); // internal attributes
    cv.setUint32(38, 0x20, true); // external attributes (archive)
    cv.setUint32(42, offset >>> 0, true); // local header offset
    cdh.set(nameBytes, 46);
    centralRecords.push(cdh);

    offset += lfh.byteLength + dataSize;
  }

  const cdOffset = offset;
  let cdSize = 0;
  for (let i = 0; i < centralRecords.length; i += 1) {
    outChunks.push(centralRecords[i]);
    cdSize += centralRecords[i].byteLength;
  }

  // End of Central Directory (22 bytes)
  const eocd = new Uint8Array(22);
  const ev = new DataView(eocd.buffer);
  ev.setUint32(0, 0x06054b50, true);
  ev.setUint16(4, 0, true);
  ev.setUint16(6, 0, true);
  ev.setUint16(8, entries.length, true);
  ev.setUint16(10, entries.length, true);
  ev.setUint32(12, cdSize >>> 0, true);
  ev.setUint32(16, cdOffset >>> 0, true);
  ev.setUint16(20, 0, true);
  outChunks.push(eocd);

  return {
    chunks: outChunks,
    totalSize: cdOffset + cdSize + eocd.byteLength
  };
}

function setUint64LE(view, byteOffset, value) {
  const lo = value >>> 0;
  const hi = Math.floor(value / 4294967296) >>> 0;
  view.setUint32(byteOffset, lo, true);
  view.setUint32(byteOffset + 4, hi, true);
}

function sanitizeFileName(rawTitle) {
  const cleaned = String(rawTitle || '')
    .replace(/[<>:"/\\|?*\x00-\x1f]/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
  return cleaned || '우리 고장 당진 e교과서';
}

async function fetchBytes(url) {
  const res = await fetch(url, { cache: 'no-cache' });
  if (!res.ok) {
    throw new Error(`리소스를 불러오지 못했습니다 (${res.status}): ${url}`);
  }
  return new Uint8Array(await res.arrayBuffer());
}

async function fetchText(url) {
  const res = await fetch(url, { cache: 'no-cache' });
  if (!res.ok) {
    throw new Error(`파일을 불러오지 못했습니다 (${res.status}): ${url}`);
  }
  return res.text();
}

function resolvePdfRelPath(pdfUrl) {
  const clean = String(pdfUrl || '').split('#')[0].split('?')[0].trim();
  const match = clean.match(/^\.?\/?(books\/[^/?#]+\.pdf)$/i);
  if (match) {
    return match[1];
  }
  return 'books/textbook.pdf';
}

async function resolveQrItems(pdfUrl, qrLinks) {
  if (Array.isArray(qrLinks) && qrLinks.length > 0) {
    return qrLinks;
  }
  const clean = String(pdfUrl || '').split('#')[0].split('?')[0].trim();
  if (!/\.pdf$/i.test(clean)) {
    return [];
  }
  const qrUrl = clean.replace(/\.pdf$/i, '.qr.json');
  try {
    const res = await fetch(qrUrl, { cache: 'no-cache' });
    if (!res.ok) return [];
    const data = await res.json();
    return Array.isArray(data && data.items) ? data.items : [];
  } catch {
    return [];
  }
}

export async function exportPortableExeZip(options) {
  const {
    bookTitle,
    pdfUrl,
    pdfDoc,
    totalRawPages,
    activePages,
    tocItems,
    hotspots,
    qrLinks,
    onProgress
  } = options || {};

  const notify = typeof onProgress === 'function' ? onProgress : () => {};

  if (!pdfDoc && !pdfUrl) {
    throw new Error('내보낼 PDF 교과서가 아직 열리지 않았습니다.');
  }

  notify('오프라인 실행기 및 웹 리소스를 수집하는 중...');

  const [
    stubBytes,
    offlineFirebaseJs,
    pdfMinJsBytes,
    pdfWorkerJsBytes,
    indexHtmlRaw,
    stylesCssBytes,
    appJsRaw,
    faviconSvgBytes,
    sampleDataJsBytes
  ] = await Promise.all([
    fetchBytes('./desktop-exe/launcher-stub.exe'),
    fetchBytes('./desktop-exe/offline-firebase-service.js'),
    fetchBytes('./desktop-exe/vendor/pdfjs/pdf.min.js'),
    fetchBytes('./desktop-exe/vendor/pdfjs/pdf.worker.min.js'),
    fetchText('./index.html'),
    fetchBytes('./styles.css'),
    fetchText('./app.js'),
    fetchBytes('./favicon.svg'),
    fetchBytes('./sample-data.js')
  ]);

  notify('PDF 본문과 QR 링크·버튼 데이터를 패키징하는 중...');

  let pdfBytes;
  if (pdfDoc && typeof pdfDoc.getData === 'function') {
    pdfBytes = new Uint8Array(await pdfDoc.getData());
  } else {
    pdfBytes = await fetchBytes(pdfUrl);
  }

  const cleanTitle = String(bookTitle || '').trim() || '우리 고장 당진 e교과서';
  const safeBaseName = sanitizeFileName(cleanTitle);
  const pdfRelPath = resolvePdfRelPath(pdfUrl);
  const normalizedPdfUrl = `./${pdfRelPath}`;
  const qrRelPath = pdfRelPath.replace(/\.pdf$/i, '.qr.json');
  const qrItems = await resolveQrItems(pdfUrl, qrLinks);

  const patchedIndexHtml = indexHtmlRaw
    .replace(
      'https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.min.js',
      './vendor/pdfjs/pdf.min.js'
    )
    .replace(/^\s*<link[^>]+fonts\.(googleapis|gstatic)\.com[^>]*>\r?\n?/gim, '')
    .replace(/^\s*<script[^>]+firebase-config\.js[^>]*><\/script>\r?\n?/gim, '')
    .replace('</head>', '  <style>#enterEditorBtn { display: none !important; }</style>\r\n</head>');

  const patchedAppJs = appJsRaw.replace(
    'https://cdnjs.cloudflare.com/ajax/libs/pdf.js/3.11.174/pdf.worker.min.js',
    './vendor/pdfjs/pdf.worker.min.js'
  );

  const offlineData = {
    exportedAt: new Date().toISOString(),
    books: {
      'dangjin-2026': {
        title: cleanTitle,
        pdfUrl: normalizedPdfUrl,
        totalRawPages: Number(totalRawPages) || 0,
        activePages: Array.isArray(activePages) ? activePages : [],
        tocItems: Array.isArray(tocItems) ? tocItems : [],
        hotspots: Array.isArray(hotspots) ? hotspots : []
      }
    }
  };

  const qrPayload = {
    source: pdfRelPath,
    totalPages: Number(totalRawPages) || 0,
    items: qrItems
  };

  const innerEntries = [
    { name: 'index.html', chunks: [textEncoder.encode(patchedIndexHtml)] },
    { name: 'styles.css', chunks: [stylesCssBytes] },
    { name: 'app.js', chunks: [textEncoder.encode(patchedAppJs)] },
    { name: 'firebase-service.js', chunks: [offlineFirebaseJs] },
    { name: 'favicon.svg', chunks: [faviconSvgBytes] },
    { name: 'sample-data.js', chunks: [sampleDataJsBytes] },
    { name: 'vendor/pdfjs/pdf.min.js', chunks: [pdfMinJsBytes] },
    { name: 'vendor/pdfjs/pdf.worker.min.js', chunks: [pdfWorkerJsBytes] },
    { name: 'offline-data.json', chunks: [textEncoder.encode(JSON.stringify(offlineData, null, 2))] },
    { name: pdfRelPath, chunks: [pdfBytes] },
    { name: qrRelPath, chunks: [textEncoder.encode(JSON.stringify(qrPayload, null, 2))] }
  ];

  notify('단일 실행 파일(.exe)과 ZIP 압축본을 조립하는 중...');

  const innerZip = buildZipChunks(innerEntries);
  const footer = new Uint8Array(24);
  const fv = new DataView(footer.buffer);
  setUint64LE(fv, 0, stubBytes.byteLength);
  setUint64LE(fv, 8, innerZip.totalSize);
  footer.set(textEncoder.encode('DJTBEXE1'), 16);

  const exeChunks = [stubBytes, ...innerZip.chunks, footer];
  const exeName = `${safeBaseName}.exe`;
  const zipName = `${safeBaseName}_USB.zip`;

  const readmeText = [
    `${cleanTitle} - USB 휴대용 실행 파일 안내`,
    '==================================================',
    '',
    '1. 압축을 푼 뒤 아래 실행 파일(.exe)을 USB에 복사하세요.',
    `   - ${exeName}`,
    '',
    '2. 학교·교실 Windows PC에 USB를 꽂고 위 파일을 더블클릭하면',
    '   인터넷 연결 없이도 PDF, 목차, 정답/버튼, 필기 기능이 바로 실행됩니다.',
    '   (QR 코드·외부 웹 링크를 열 때만 인터넷 연결이 필요합니다.)',
    '',
    '3. 처음 실행하는 PC에서 Windows SmartScreen("Windows의 PC 보호") 창이 뜨면',
    '   [추가 정보] -> [실행]을 눌러 주세요.',
    ''
  ].join('\r\n');

  const outerZip = buildZipChunks([
    { name: exeName, chunks: exeChunks },
    { name: '사용방법.txt', chunks: [textEncoder.encode(readmeText)] }
  ]);

  const zipBlob = new Blob(outerZip.chunks, { type: 'application/zip' });
  const downloadUrl = URL.createObjectURL(zipBlob);
  const anchor = document.createElement('a');
  anchor.href = downloadUrl;
  anchor.download = zipName;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  setTimeout(() => URL.revokeObjectURL(downloadUrl), 10000);

  return {
    zipName,
    exeName,
    zipSize: zipBlob.size
  };
}
