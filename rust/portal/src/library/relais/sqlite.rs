//! Windows SQLite in memory or a pinned deployment file opened read-only. A missing API is an unavailable export, never a
//! missing DLL at client startup. No path, URL, extension or SQL from a ticket.
use super::{BAD, Result};
use serde_json::Value;
use std::{
    ffi::{CStr, CString, c_char, c_void},
    ptr::{null, null_mut},
    sync::OnceLock,
};
use windows_sys::Win32::System::LibraryLoader::{
    GetProcAddress, LOAD_LIBRARY_SEARCH_SYSTEM32, LoadLibraryExW,
};
type Ptr = *mut c_void;
const MISSING: &str = "La version de SQLite fournie par Windows ne permet pas cet export.";
const FAILED: &str = "Le fichier SQLite de Relais n’a pas pu être construit ou vérifié.";
macro_rules! sqlite{
    ($($name:ident($($arg:ty),*) -> $ret:ty),* $(,)?)=>{
        struct Api{$($name:unsafe extern "C" fn($($arg),*)->$ret,)*}
        impl Api{
            fn system()->Result<&'static Api>{
                static API:OnceLock<Result<Api>>=OnceLock::new();
                API.get_or_init(||{
                    let dll:Vec<u16>="winsqlite3.dll\0".encode_utf16().collect();
                    // SAFETY: resolve only functions with the SQLite C ABI from
                    // System32. The module stays loaded for the process lifetime.
                    unsafe{
                        let h=LoadLibraryExW(dll.as_ptr(),null_mut(),LOAD_LIBRARY_SEARCH_SYSTEM32);
                        if h.is_null(){return Err(MISSING)}
                        Ok(Self{$($name:std::mem::transmute::<unsafe extern "system" fn()->isize,unsafe extern "C" fn($($arg),*)->$ret>(
                            GetProcAddress(h,concat!("sqlite3_",stringify!($name),"\0").as_ptr()).ok_or(MISSING)?),)*})
                    }
                }).as_ref().map_err(|e|*e)
            }
        }
    }
}
sqlite!(
    open_v2(*const c_char,*mut Ptr,i32,*const c_char)->i32,
    close_v2(Ptr)->i32,
    prepare_v2(Ptr,*const c_char,i32,*mut Ptr,*mut *const c_char)->i32,
    finalize(Ptr)->i32, step(Ptr)->i32,
    bind_text(Ptr,i32,*const c_char,i32,Option<unsafe extern "C" fn(Ptr)>)->i32,
    bind_int64(Ptr,i32,i64)->i32,bind_null(Ptr,i32)->i32,
    column_count(Ptr)->i32,column_type(Ptr,i32)->i32,column_text(Ptr,i32)->*const c_char,
    serialize(Ptr,*const c_char,*mut i64,u32)->*mut u8,free(Ptr)->()
);
pub(in crate::library) struct Db {
    api: &'static Api,
    db: Ptr,
}
impl Drop for Db {
    fn drop(&mut self) {
        // SAFETY: the unique owner closes only after all borrowed statements.
        unsafe {
            (self.api.close_v2)(self.db);
        }
    }
}
struct Statement<'a>(&'a Db, Ptr);
impl Drop for Statement<'_> {
    fn drop(&mut self) {
        // SAFETY: only constructed for a non-null SQLite statement handle.
        unsafe {
            (self.0.api.finalize)(self.1);
        }
    }
}
struct Image(&'static Api, *mut u8);
impl Drop for Image {
    fn drop(&mut self) {
        // SAFETY: sqlite3_serialize returned this allocation with flags=0.
        unsafe { (self.0.free)(self.1.cast()) }
    }
}
impl Db {
    pub(in crate::library) fn memory() -> Result<Self> {
        let api = Api::system()?;
        let mut db = null_mut();
        // SAFETY: output pointer is valid and the constant name is terminated.
        let code = unsafe { (api.open_v2)(c":memory:".as_ptr(), &mut db, 6, null()) };
        if db.is_null() {
            return Err(FAILED);
        }
        let db = Self { api, db };
        if code != 0 {
            return Err(FAILED);
        }
        db.run("PRAGMA temp_store=MEMORY", &[])?;
        db.run("PRAGMA foreign_keys=ON", &[])?;
        db.run("PRAGMA page_size=4096", &[])?;
        db.run("PRAGMA max_page_count=131072", &[])?;
        Ok(db)
    }
    pub(in crate::library) fn run(
        &self,
        sql: &str,
        values: &[Value],
    ) -> Result<Vec<Vec<Option<String>>>> {
        let sql = CString::new(sql).map_err(|_| BAD)?;
        let mut raw = null_mut();
        let a = self.api;
        // SAFETY: sql is a valid C string. Text bindings use SQLITE_STATIC
        // and borrow immutable values until the local statement is finalized.
        unsafe {
            if (a.prepare_v2)(self.db, sql.as_ptr(), -1, &mut raw, null_mut()) != 0 || raw.is_null()
            {
                return Err(FAILED);
            }
            let _guard = Statement(self, raw);
            for (i, v) in values.iter().enumerate() {
                let n = i as i32 + 1;
                let code = match v {
                    Value::String(s) if !s.contains('\0') && s.len() <= 8 * 1024 * 1024 => {
                        (a.bind_text)(raw, n, s.as_ptr().cast(), s.len() as i32, None)
                    }
                    Value::Number(x) => (a.bind_int64)(raw, n, x.as_i64().ok_or(BAD)?),
                    Value::Null => (a.bind_null)(raw, n),
                    _ => return Err(BAD),
                };
                if code != 0 {
                    return Err(FAILED);
                }
            }
            let mut rows = vec![];
            loop {
                match (a.step)(raw) {
                    101 => return Ok(rows),
                    100 if rows.len() < 1000 => {
                        let mut row = vec![];
                        for i in 0..(a.column_count)(raw) {
                            if (a.column_type)(raw, i) == 5 {
                                row.push(None);
                                continue;
                            }
                            let p = (a.column_text)(raw, i);
                            if p.is_null() {
                                return Err(FAILED);
                            }
                            row.push(Some(
                                CStr::from_ptr(p).to_str().map_err(|_| BAD)?.to_owned(),
                            ));
                        }
                        rows.push(row);
                    }
                    _ => return Err(FAILED),
                }
            }
        }
    }
    pub(in crate::library) fn image<T>(&self, write: impl FnOnce(&[u8]) -> Result<T>) -> Result<T> {
        let mut len = 0i64;
        // SAFETY: non-null data belongs to image, which outlives the slice.
        let bytes = unsafe { (self.api.serialize)(self.db, c"main".as_ptr(), &mut len, 0) };
        if bytes.is_null() {
            return Err(FAILED);
        }
        let image = Image(self.api, bytes);
        if !(1..=512 * 1024 * 1024).contains(&len) {
            return Err(FAILED);
        }
        write(unsafe { std::slice::from_raw_parts(image.1, len as usize) })
    }
}

const SQLITE_OPEN_READONLY: i32 = 1;
const SQLITE_OPEN_PRIVATECACHE: i32 = 0x40000;
const SQLITE_OPEN_NOMUTEX: i32 = 0x8000;

impl Db {
    pub(in crate::library) fn file_readonly(path: &std::path::Path) -> Result<Self> {
        let api = Api::system()?;
        let name = CString::new(path.to_str().ok_or(FAILED)?).map_err(|_| FAILED)?;
        let mut db = null_mut();
        // SAFETY: name est UTF-8 terminé par NUL, pointeur de sortie valide, lecture seule.
        let code = unsafe {
            (api.open_v2)(
                name.as_ptr(),
                &mut db,
                SQLITE_OPEN_READONLY | SQLITE_OPEN_PRIVATECACHE | SQLITE_OPEN_NOMUTEX,
                null(),
            )
        };
        if db.is_null() {
            return Err(FAILED);
        }
        let db = Self { api, db };
        if code != 0 {
            return Err(FAILED);
        }
        db.run("PRAGMA trusted_schema=OFF", &[])?;
        db.run("PRAGMA query_only=ON", &[])?;
        db.run("PRAGMA temp_store=MEMORY", &[])?;
        Ok(db)
    }
}
