//! Port isolé Windows x86_64 des méthodes Vectors et Rank de llama.cpp b13077.
//! Un seul module, std + windows-sys 0.61, CPU uniquement, sans service, port, journal ou persistance.
//! Le parent vérifie les hachages, fournit bin et les poids, et exécute ce calcul dans un enfant isolé qui finit après l'appel.

use std::ffi::{CString, c_char, c_void};
use std::os::windows::ffi::OsStrExt;
use std::path::Path;
use std::ptr;

use windows_sys::Win32::Foundation::{FreeLibrary, HMODULE};
use windows_sys::Win32::System::LibraryLoader::{
    GetProcAddress, LoadLibraryExW, SetDefaultDllDirectories, SetDllDirectoryW,
};

pub const VECTOR_TOKENS: u32 = 512;
pub const RANK_CONTEXT_TOKENS: u32 = 1024;
pub const RANK_QUESTION_TOKENS: usize = 256;
pub const RANK_SPECIAL_TOKENS: u32 = 4;
pub const RANK_POOLING_TYPE: i32 = 4; // LLAMA_POOLING_TYPE_RANK

const PROCESS_ENCODE: i32 = 0; // LLAMA_PROCESS_TYPE_ENCODE
const LOAD_FLAGS: u32 = 0x0000_0900; // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32
const DEFAULT_DIRS: u32 = 0x0000_0c00;

// ABI include/llama.h, b13077, telle que transmise par RelaisLlamaNative.
#[repr(C)]
#[derive(Clone, Copy)]
pub struct ModelParams {
    pub devices: *mut c_void,
    pub tensor_buft_overrides: *mut c_void,
    pub n_gpu_layers: i32,
    pub split_mode: i32,
    pub load_mode: i32,
    pub lazy_mode: i32,
    pub main_gpu: i32,
    pub tensor_split: *mut c_void,
    pub progress_callback: *mut c_void,
    pub progress_callback_user_data: *mut c_void,
    pub kv_overrides: *mut c_void,
    pub vocab_only: u8,
    pub check_tensors: u8,
    pub use_extra_bufts: u8,
    pub no_host: u8,
    pub no_alloc: u8,
    pub load_mtp: u8,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct ContextParams {
    pub n_ctx: u32,
    pub n_batch: u32,
    pub n_ubatch: u32,
    pub n_seq_max: u32,
    pub n_rs_seq: u32,
    pub n_outputs_max: u32,
    pub n_outputs_max_per_seq: u32,
    pub n_threads: i32,
    pub n_threads_batch: i32,
    pub ctx_type: i32,
    pub rope_scaling_type: i32,
    pub pooling_type: i32,
    pub attention_type: i32,
    pub flash_attn_type: i32,
    pub rope_freq_base: f32,
    pub rope_freq_scale: f32,
    pub yarn_ext_factor: f32,
    pub yarn_attn_factor: f32,
    pub yarn_beta_fast: f32,
    pub yarn_beta_slow: f32,
    pub yarn_orig_ctx: u32,
    pub cb_eval: *mut c_void,
    pub cb_eval_user_data: *mut c_void,
    pub type_k: i32,
    pub type_v: i32,
    pub moe_cache_size: usize,
    pub moe_cache_cpu_share: f32,
    pub abort_callback: *mut c_void,
    pub abort_callback_data: *mut c_void,
    pub embeddings: u8,
    pub offload_kqv: u8,
    pub no_perf: u8,
    pub op_offload: u8,
    pub swa_full: u8,
    pub kv_unified: u8,
    pub samplers: *mut c_void,
    pub n_samplers: usize,
    pub ctx_other: *mut c_void,
}

const _: () = assert!(std::mem::size_of::<ModelParams>() == 80);
const _: () = assert!(std::mem::size_of::<ContextParams>() == 176);

type LogCallback = unsafe extern "C" fn(i32, *const c_char, *mut c_void);
type FnLogSet = unsafe extern "C" fn(LogCallback, *mut c_void);
type FnBackendInit = unsafe extern "C" fn();
type FnModelDefaultParams = unsafe extern "C" fn() -> ModelParams;
type FnContextDefaultParams = unsafe extern "C" fn() -> ContextParams;
type FnLoadModel = unsafe extern "C" fn(*const c_char, ModelParams) -> *mut c_void;
type FnFree = unsafe extern "C" fn(*mut c_void);
type FnInitContext = unsafe extern "C" fn(*mut c_void, ContextParams) -> *mut c_void;
type FnGetHandle = unsafe extern "C" fn(*mut c_void) -> *mut c_void;
type FnMemoryClear = unsafe extern "C" fn(*mut c_void, u8);
type FnMetaValStr = unsafe extern "C" fn(*mut c_void, *const c_char, *mut u8, usize) -> i32;
type FnChatTemplate = unsafe extern "C" fn(*mut c_void, *const c_char) -> *const c_char;
type FnTokenize = unsafe extern "C" fn(*mut c_void, *const u8, i32, *mut i32, i32, u8, u8) -> i32;
type FnBatchAddToken = unsafe extern "C" fn(*mut c_void, i32, i32) -> i32;
type FnBatchSetPos = unsafe extern "C" fn(*mut c_void, i32, *const i32) -> u8;
type FnBatchSetOutput = unsafe extern "C" fn(*mut c_void, i32, u8) -> u8;
type FnProcess = unsafe extern "C" fn(*mut c_void, i32, *mut c_void) -> i32;
type FnGetEmbeddingsSeq = unsafe extern "C" fn(*mut c_void, i32) -> *const f32;
type FnModelNEmbd = unsafe extern "C" fn(*mut c_void) -> i32;
type FnModelNClsOut = unsafe extern "C" fn(*mut c_void) -> u32;
type FnVocabSpecial = unsafe extern "C" fn(*mut c_void) -> i32;
type FnVocabAddSpecial = unsafe extern "C" fn(*mut c_void) -> u8;
type FnLoadBackends = unsafe extern "C" fn(*const c_char);

unsafe extern "C" fn silent_log(_level: i32, _text: *const c_char, _user_data: *mut c_void) {}

#[derive(Clone, Copy)]
struct RankSpecials {
    bos: i32,
    eos: i32,
    sep: i32,
    add_bos: bool,
    add_eos: bool,
    add_sep: bool,
}

fn to_wide(path: &Path) -> Vec<u16> {
    path.as_os_str()
        .encode_wide()
        .chain(std::iter::once(0))
        .collect()
}

fn load_library(bin: &Path, name: &str) -> Result<HMODULE, &'static str> {
    let path = bin.join(name);
    if !path.is_file() {
        return Err("missing-bin");
    }
    let wide = to_wide(&path);
    let handle = unsafe { LoadLibraryExW(wide.as_ptr(), ptr::null_mut(), LOAD_FLAGS) };
    if handle.is_null() {
        return Err("load-library");
    }
    Ok(handle)
}

// All symbols are from the verified b13077 package. Bind concrete function
// pointer types at each call site so an ABI width mismatch fails to compile.
macro_rules! symbol {
    ($handle:expr,$name:literal,$ty:ty) => {{
        let addr = unsafe { GetProcAddress($handle, concat!($name, "\0").as_ptr()) }
            .ok_or("missing-export")?;
        unsafe { std::mem::transmute::<unsafe extern "system" fn() -> isize, $ty>(addr) }
    }};
}

fn rank_tokens(question: &[i32], passage: &[i32], specials: &RankSpecials) -> Vec<i32> {
    let mut tokens = Vec::with_capacity(question.len() + passage.len() + 3);
    if specials.add_bos {
        tokens.push(specials.bos);
    }
    tokens.extend_from_slice(question);
    if specials.add_eos {
        tokens.push(specials.eos);
    }
    if specials.add_sep {
        tokens.push(specials.sep);
    }
    tokens.extend_from_slice(passage);
    if specials.add_eos {
        tokens.push(specials.eos);
    }
    tokens
}

struct Engine {
    llama: HMODULE,
    model_default_params: FnModelDefaultParams,
    context_default_params: FnContextDefaultParams,
    model_load_from_file: FnLoadModel,
    model_free: FnFree,
    init_from_model: FnInitContext,
    free_context: FnFree,
    get_memory: FnGetHandle,
    memory_clear: FnMemoryClear,
    meta_val_str: FnMetaValStr,
    chat_template: FnChatTemplate,
    tokenize: FnTokenize,
    batch_init: FnGetHandle,
    batch_free: FnFree,
    batch_clear: FnFree,
    batch_add_token: FnBatchAddToken,
    batch_set_pos: FnBatchSetPos,
    batch_set_output: FnBatchSetOutput,
    process: FnProcess,
    get_embeddings_seq: FnGetEmbeddingsSeq,
    model_n_embd: FnModelNEmbd,
    model_get_vocab: FnGetHandle,
    model: *mut c_void,
    ctx: *mut c_void,
    batch: *mut c_void,
    vocab: *mut c_void,
}

impl Engine {
    fn new(bin: &Path) -> Result<Self, &'static str> {
        if unsafe { SetDefaultDllDirectories(DEFAULT_DIRS) } == 0 {
            return Err("dll-directory");
        }
        let llama = load_library(bin, "llama.dll")?;
        let ggml = match load_library(bin, "ggml.dll") {
            Ok(h) => h,
            Err(e) => {
                unsafe { FreeLibrary(llama) };
                return Err(e);
            }
        };
        match Self::init(llama, ggml, bin) {
            Ok(engine) => Ok(engine),
            Err(e) => {
                unsafe {
                    FreeLibrary(llama);
                    FreeLibrary(ggml);
                }
                Err(e)
            }
        }
    }

    fn init(llama: HMODULE, ggml: HMODULE, bin: &Path) -> Result<Self, &'static str> {
        let log_set = symbol!(llama, "llama_log_set", FnLogSet);
        let backend_init = symbol!(llama, "llama_backend_init", FnBackendInit);
        let load_backends = symbol!(ggml, "ggml_backend_load_all_from_path", FnLoadBackends);
        let engine = Self {
            llama,
            model_default_params: symbol!(
                llama,
                "llama_model_default_params",
                FnModelDefaultParams
            ),
            context_default_params: symbol!(
                llama,
                "llama_context_default_params",
                FnContextDefaultParams
            ),
            model_load_from_file: symbol!(llama, "llama_model_load_from_file", FnLoadModel),
            model_free: symbol!(llama, "llama_model_free", FnFree),
            init_from_model: symbol!(llama, "llama_init_from_model", FnInitContext),
            free_context: symbol!(llama, "llama_free", FnFree),
            get_memory: symbol!(llama, "llama_get_memory", FnGetHandle),
            memory_clear: symbol!(llama, "llama_memory_clear", FnMemoryClear),
            meta_val_str: symbol!(llama, "llama_model_meta_val_str", FnMetaValStr),
            chat_template: symbol!(llama, "llama_model_chat_template", FnChatTemplate),
            tokenize: symbol!(llama, "llama_tokenize", FnTokenize),
            batch_init: symbol!(llama, "llama_batch_ext_init", FnGetHandle),
            batch_free: symbol!(llama, "llama_batch_ext_free", FnFree),
            batch_clear: symbol!(llama, "llama_batch_ext_clear", FnFree),
            batch_add_token: symbol!(llama, "llama_batch_ext_add_token", FnBatchAddToken),
            batch_set_pos: symbol!(llama, "llama_batch_ext_set_pos", FnBatchSetPos),
            batch_set_output: symbol!(llama, "llama_batch_ext_set_output_logits", FnBatchSetOutput),
            process: symbol!(llama, "llama_process", FnProcess),
            get_embeddings_seq: symbol!(llama, "llama_get_embeddings_seq", FnGetEmbeddingsSeq),
            model_n_embd: symbol!(llama, "llama_model_n_embd", FnModelNEmbd),
            model_get_vocab: symbol!(llama, "llama_model_get_vocab", FnGetHandle),
            model: ptr::null_mut(),
            ctx: ptr::null_mut(),
            batch: ptr::null_mut(),
            vocab: ptr::null_mut(),
        };
        unsafe { log_set(silent_log, ptr::null_mut()) };
        let wide = to_wide(bin);
        if unsafe { SetDllDirectoryW(wide.as_ptr()) } == 0 {
            return Err("dll-directory");
        }
        let bin_c = CString::new(bin.to_str().ok_or("bin-path")?).map_err(|_| "bin-path")?;
        unsafe {
            load_backends(bin_c.as_ptr());
            backend_init();
        }
        Ok(engine)
    }

    fn teardown(&mut self) {
        unsafe {
            if !self.batch.is_null() {
                (self.batch_free)(self.batch);
                self.batch = ptr::null_mut();
            }
            if !self.ctx.is_null() {
                (self.free_context)(self.ctx);
                self.ctx = ptr::null_mut();
            }
            if !self.model.is_null() {
                (self.model_free)(self.model);
                self.model = ptr::null_mut();
                self.vocab = ptr::null_mut();
            }
        }
    }

    fn load_model(&mut self, weights: &Path) -> Result<(), &'static str> {
        self.teardown();
        let c_path =
            CString::new(weights.to_str().ok_or("weights-path")?).map_err(|_| "weights-path")?;
        let mut params = unsafe { (self.model_default_params)() };
        params.n_gpu_layers = 0; // CPU uniquement, aucun device, aucun override.
        let model = unsafe { (self.model_load_from_file)(c_path.as_ptr(), params) };
        if model.is_null() {
            return Err("model-load");
        }
        let vocab = unsafe { (self.model_get_vocab)(model) };
        if vocab.is_null() {
            unsafe { (self.model_free)(model) };
            return Err("model-load");
        }
        self.model = model;
        self.vocab = vocab;
        Ok(())
    }

    fn make_context(&mut self, n_ctx: u32, pooling: Option<i32>) -> Result<(), &'static str> {
        unsafe {
            if !self.batch.is_null() {
                (self.batch_free)(self.batch);
                self.batch = ptr::null_mut();
            }
            if !self.ctx.is_null() {
                (self.free_context)(self.ctx);
                self.ctx = ptr::null_mut();
            }
        }
        let mut params = unsafe { (self.context_default_params)() };
        params.n_ctx = n_ctx;
        params.n_batch = n_ctx;
        params.n_ubatch = n_ctx;
        params.n_threads = 2;
        params.n_threads_batch = 2;
        params.embeddings = 1;
        // Vectors : pooling laissé au défaut déclaré par les poids. Rank : forcé ci-dessous.
        if let Some(pooling) = pooling {
            params.pooling_type = pooling;
        }
        let ctx = unsafe { (self.init_from_model)(self.model, params) };
        if ctx.is_null() {
            return Err("context-create");
        }
        let batch = unsafe { (self.batch_init)(ctx) };
        if batch.is_null() {
            unsafe { (self.free_context)(ctx) };
            return Err("batch-create");
        }
        self.ctx = ctx;
        self.batch = batch;
        Ok(())
    }

    fn tokenize_text(
        &self,
        text: &[u8],
        special: u8,
        parse_special: u8,
        limit: Option<usize>,
    ) -> Result<Vec<i32>, &'static str> {
        if self.vocab.is_null() {
            return Err("model-load");
        }
        let mut cap = text.len() + 2;
        for attempt in 0..2 {
            let mut tokens = vec![0i32; cap];
            let count = unsafe {
                (self.tokenize)(
                    self.vocab,
                    text.as_ptr(),
                    text.len() as i32,
                    tokens.as_mut_ptr(),
                    cap as i32,
                    special,
                    parse_special,
                )
            };
            if count == i32::MIN {
                return Err("tokenize");
            }
            if count < 0 {
                let need = (-count) as usize;
                if special != 0 {
                    return Ok(vec![]);
                }
                if attempt == 1 || need == 0 || need > 65_536 {
                    return Err("tokenize");
                }
                cap = need;
                continue;
            }
            if count == 0 {
                return Ok(Vec::new());
            }
            tokens.truncate(count as usize);
            if let Some(limit) = limit {
                tokens.truncate(limit);
            }
            return Ok(tokens);
        }
        Err("tokenize")
    }

    fn fill(&self, tokens: &[i32]) -> Result<(), &'static str> {
        if self.batch.is_null() {
            return Err("batch-create");
        }
        unsafe { (self.batch_clear)(self.batch) };
        for (i, &token) in tokens.iter().enumerate() {
            let index = unsafe { (self.batch_add_token)(self.batch, 0, token) };
            if index != i as i32 {
                return Err("batch");
            }
            let pos = [i as i32, 0, 0, 0];
            if unsafe { (self.batch_set_pos)(self.batch, index, pos.as_ptr()) } == 0 {
                return Err("batch");
            }
            if unsafe { (self.batch_set_output)(self.batch, index, 1) } == 0 {
                return Err("batch");
            }
        }
        Ok(())
    }

    fn encode(&self, tokens: &[i32]) -> Result<*const f32, &'static str> {
        if tokens.is_empty() {
            return Err("unsupported");
        }
        let memory = unsafe { (self.get_memory)(self.ctx) };
        if !memory.is_null() {
            unsafe { (self.memory_clear)(memory, 1) };
        }
        self.fill(tokens)?;
        let status = unsafe { (self.process)(self.ctx, PROCESS_ENCODE, self.batch) };
        if status != 0 {
            return Err("process");
        }
        let ptr = unsafe { (self.get_embeddings_seq)(self.ctx, 0) };
        if ptr.is_null() {
            return Err("unsupported");
        }
        Ok(ptr)
    }

    fn meta(&self, key: &str) -> Option<String> {
        if self.model.is_null() {
            return None;
        }
        let c_key = CString::new(key).ok()?;
        let mut buffer = vec![0u8; 512];
        let len = unsafe {
            (self.meta_val_str)(
                self.model,
                c_key.as_ptr(),
                buffer.as_mut_ptr(),
                buffer.len(),
            )
        };
        if len < 0 || len as usize > buffer.len() {
            return None;
        }
        String::from_utf8(buffer[..len as usize].to_vec()).ok()
    }

    fn validate_rank(&self) -> Result<RankSpecials, &'static str> {
        if let Some(architecture) = self.meta("general.architecture")
            && !architecture.is_empty()
            && let Some(pooling) = self.meta(&format!("{architecture}.pooling_type"))
            && pooling != RANK_POOLING_TYPE.to_string()
        {
            return Err("invalid-pooling");
        }
        let n_cls_out = symbol!(self.llama, "llama_model_n_cls_out", FnModelNClsOut);
        if unsafe { n_cls_out(self.model) } != 1 {
            return Err("cls-out");
        }
        let c_rerank = CString::new("rerank").map_err(|_| "unsupported")?;
        if !unsafe { (self.chat_template)(self.model, c_rerank.as_ptr()) }.is_null() {
            return Err("rerank-template");
        }
        let bos_fn = symbol!(self.llama, "llama_vocab_bos", FnVocabSpecial);
        let eos_fn = symbol!(self.llama, "llama_vocab_eos", FnVocabSpecial);
        let sep_fn = symbol!(self.llama, "llama_vocab_sep", FnVocabSpecial);
        let add_bos_fn = symbol!(self.llama, "llama_vocab_get_add_bos", FnVocabAddSpecial);
        let add_eos_fn = symbol!(self.llama, "llama_vocab_get_add_eos", FnVocabAddSpecial);
        let add_sep_fn = symbol!(self.llama, "llama_vocab_get_add_sep", FnVocabAddSpecial);
        let bos = unsafe { bos_fn(self.vocab) };
        let eos_raw = unsafe { eos_fn(self.vocab) };
        let sep = unsafe { sep_fn(self.vocab) };
        let eos = if eos_raw < 0 { sep } else { eos_raw };
        let specials = RankSpecials {
            bos,
            eos,
            sep,
            add_bos: unsafe { add_bos_fn(self.vocab) } != 0,
            add_eos: unsafe { add_eos_fn(self.vocab) } != 0,
            add_sep: unsafe { add_sep_fn(self.vocab) } != 0,
        };
        if (specials.add_bos && specials.bos < 0)
            || (specials.add_eos && specials.eos < 0)
            || (specials.add_sep && specials.sep < 0)
        {
            return Err("invalid-specials");
        }
        Ok(specials)
    }

    fn run_vectors(&mut self, texts: &[String]) -> Result<Vec<Vec<f32>>, &'static str> {
        let size = unsafe { (self.model_n_embd)(self.model) };
        if size != 1024 {
            return Err("invalid-embedding");
        }
        self.make_context(VECTOR_TOKENS, None)?;
        let mut out = Vec::with_capacity(texts.len());
        for text in texts {
            let tokens = self.tokenize_text(text.as_bytes(), 1, 0, Some(VECTOR_TOKENS as usize))?;
            if tokens.is_empty() {
                out.push(vec![0.0; size as usize]);
                continue;
            }
            let ptr = self.encode(&tokens)?;
            let mut vec = vec![0.0f32; size as usize];
            unsafe { ptr::copy_nonoverlapping(ptr, vec.as_mut_ptr(), size as usize) };
            out.push(vec);
        }
        Ok(out)
    }

    fn score(
        &self,
        query: &str,
        passage: &str,
        specials: &RankSpecials,
    ) -> Result<f32, &'static str> {
        let query_tokens =
            self.tokenize_text(query.as_bytes(), 0, 0, Some(RANK_QUESTION_TOKENS))?;
        let doc_limit =
            (RANK_CONTEXT_TOKENS - RANK_QUESTION_TOKENS as u32 - RANK_SPECIAL_TOKENS) as usize;
        let passage_tokens = self.tokenize_text(passage.as_bytes(), 0, 0, Some(doc_limit))?;
        let tokens = rank_tokens(&query_tokens, &passage_tokens, specials);
        if tokens.is_empty() {
            return Ok(0.0);
        }
        let ptr = self.encode(&tokens)?;
        let mut one = [0.0f32; 1];
        unsafe { ptr::copy_nonoverlapping(ptr, one.as_mut_ptr(), 1) };
        Ok(one[0])
    }

    fn run_rank(&mut self, query: &str, texts: &[String]) -> Result<Vec<Vec<f32>>, &'static str> {
        let specials = self.validate_rank()?;
        self.make_context(RANK_CONTEXT_TOKENS, Some(RANK_POOLING_TYPE))?;
        let mut out = Vec::with_capacity(texts.len());
        for passage in texts {
            out.push(vec![self.score(query, passage, &specials)?]);
        }
        Ok(out)
    }

    fn run(
        &mut self,
        weights: &Path,
        query: Option<&str>,
        texts: &[String],
    ) -> Result<Vec<Vec<f32>>, &'static str> {
        self.load_model(weights)?;
        match query {
            Some(query) => self.run_rank(query, texts),
            None => self.run_vectors(texts),
        }
    }
}

// ggml owns a process-global registry and may still hold references to its
// backends. Leave verified DLLs mapped until this short-lived worker exits.
impl Drop for Engine {
    fn drop(&mut self) {
        self.teardown()
    }
}

/// Ranking si `query` est `Some` (chaque résultat = `vec![score]`), sinon Vectors.
/// `texts` vide : `Ok(vec![])` sans charger de DLL.
pub fn compute(
    bin: &Path,
    weights: &Path,
    query: Option<&str>,
    texts: &[String],
) -> Result<Vec<Vec<f32>>, &'static str> {
    if texts.is_empty() {
        return Ok(Vec::new());
    }
    let mut engine = Engine::new(bin)?;
    engine.run(weights, query, texts)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn abi_sizes_and_offsets() {
        assert_eq!(std::mem::size_of::<ModelParams>(), 80);
        assert_eq!(std::mem::size_of::<ContextParams>(), 176);
        assert_eq!(std::mem::offset_of!(ModelParams, n_gpu_layers), 16);
        assert_eq!(std::mem::offset_of!(ContextParams, pooling_type), 44);
        assert_eq!(std::mem::offset_of!(ContextParams, embeddings), 144);
        assert_eq!(std::mem::offset_of!(ContextParams, ctx_other), 168);
    }

    #[test]
    fn rank_tokens_all_specials() {
        let specials = RankSpecials {
            bos: 1,
            eos: 2,
            sep: 3,
            add_bos: true,
            add_eos: true,
            add_sep: true,
        };
        assert_eq!(
            rank_tokens(&[10, 11], &[20], &specials),
            vec![1, 10, 11, 2, 3, 20, 2]
        );
    }

    #[test]
    fn rank_tokens_no_specials() {
        let specials = RankSpecials {
            bos: 1,
            eos: 2,
            sep: 3,
            add_bos: false,
            add_eos: false,
            add_sep: false,
        };
        assert_eq!(rank_tokens(&[10, 11], &[20], &specials), vec![10, 11, 20]);
    }

    #[test]
    fn rank_tokens_eos_only() {
        let specials = RankSpecials {
            bos: 1,
            eos: 2,
            sep: 3,
            add_bos: false,
            add_eos: true,
            add_sep: false,
        };
        assert_eq!(
            rank_tokens(&[10, 11], &[20], &specials),
            vec![10, 11, 2, 20, 2]
        );
    }

    #[test]
    fn rank_limits_fit() {
        assert_eq!(
            RANK_CONTEXT_TOKENS - RANK_QUESTION_TOKENS as u32 - RANK_SPECIAL_TOKENS,
            764
        );
    }
}
