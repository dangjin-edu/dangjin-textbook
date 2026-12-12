// Offline drop-in replacement for firebase-service.js bundled inside the USB .exe.
// Reads textbook metadata, TOC, activePages, and hotspots from ./offline-data.json
// with zero external network dependencies.

let snapshotPromise = null;

function loadSnapshot() {
  if (!snapshotPromise) {
    snapshotPromise = fetch('./offline-data.json', { cache: 'no-store' })
      .then((res) => {
        if (!res.ok) {
          throw new Error(`HTTP ${res.status}`);
        }
        return res.json();
      })
      .catch((err) => {
        console.warn('Failed to load offline-data.json:', err);
        return { books: {} };
      });
  }
  return snapshotPromise;
}

function cloneData(value) {
  if (value === null || value === undefined) return value;
  return JSON.parse(JSON.stringify(value));
}

export const FirebaseTextbook = {
  isConfigured() {
    return true;
  },

  isAuthorizedAdmin() {
    return false;
  },

  getAllowedAdminEmails() {
    return [];
  },

  getCurrentUser() {
    return null;
  },

  onAuthChange(callback) {
    if (typeof callback === 'function') {
      callback(null);
    }
    return () => {};
  },

  async signInWithGoogle() {
    const err = new Error('OFFLINE_USB_MODE');
    err.code = 'OFFLINE_USB_MODE';
    throw err;
  },

  async signOutUser() {
    return;
  },

  async listTextbooks() {
    const snap = await loadSnapshot();
    const books = (snap && snap.books) || {};
    return Object.keys(books).map((id) => {
      const d = books[id] || {};
      return {
        id,
        title: d.title || id,
        pdfUrl: d.pdfUrl || ''
      };
    });
  },

  async loadTextbook(bookId) {
    const snap = await loadSnapshot();
    const books = (snap && snap.books) || {};
    if (!Object.prototype.hasOwnProperty.call(books, bookId)) {
      return null;
    }
    return cloneData(books[bookId]);
  },

  async saveTextbook() {
    throw new Error('USB 오프라인 배포판에서는 클라우드 저장을 지원하지 않습니다.');
  }
};

window.FirebaseTextbook = FirebaseTextbook;
