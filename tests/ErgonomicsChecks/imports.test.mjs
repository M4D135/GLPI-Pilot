import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';

// A name that another module exports, called here without being imported: nothing is said when the page opens, and the screen stops on the day this line runs.
// The page of a requester stayed on « Je cherche dans l'aide du service » in three versions for one such name, whenever an answer held in one line.
const root = process.env.GLPI_TEST_WEB_JS || path.join(path.dirname(fileURLToPath(import.meta.url)), '../../web/js');
const modules = new Map(fs.readdirSync(root, { recursive: true }).filter(name => /\.m?js$/.test(name)).map(name => [name, code(fs.readFileSync(path.join(root, name), 'utf8'))]));

/** The code alone. Comments, texts and expressions become a blank; what a template computes stays. */
function code(source) {
  const quiet = /\/\/[^\n]*|\/\*[\s\S]*?\*\/|'(?:[^'\\\n]|\\[\s\S])*'|"(?:[^"\\\n]|\\[\s\S])*"/y, template = /(?:[^`\\$]|\\[\s\S]|\$(?!\{))*(`|\$\{)/y;
  const pattern = /\/(?:[^/\\\n[]|\\.|\[(?:[^\]\\\n]|\\.)*\])+\/[a-z]*/y, value = /(?:^|[([{},;:=!&|?+\-*%~^<>]|\b(?:return|typeof|case|in|of|do|else|await|yield))\s*$/;
  const depths = [];
  let kept = '', at = 0;
  const skip = expression => { expression.lastIndex = at; const found = expression.exec(source); if (found) at = expression.lastIndex; return found; };
  const inTemplate = () => { if (skip(template)?.[1] === '${') depths.push(0); };
  while (at < source.length) {
    if (skip(quiet) || source[at] === '/' && value.test(kept.slice(-30)) && skip(pattern)) { kept += " '' "; continue; }
    const sign = source[at++];
    if (sign === '`') { kept += " '' "; inTemplate(); continue; }
    if (sign === '}' && depths.at(-1) === 0) { depths.pop(); kept += ' '; inTemplate(); continue; }
    if (depths.length && (sign === '{' || sign === '}')) depths[depths.length - 1] += sign === '{' ? 1 : -1;
    kept += sign;
  }
  return kept;
}
function exported(text) {
  const listed = [...text.matchAll(/\bexport\s*(?:const\s*)?\{([^}]*)\}/g)].flatMap(found => found[1].split(',').map(item => item.split(/\bas\b|:/).at(-1).trim()));
  return [...listed, ...[...text.matchAll(/\bexport\s+(?:async\s+)?(?:function\s*\*?|class|const|let|var)\s+([\w$]+)/g)].map(found => found[1])].filter(Boolean);
}
function missing(text, names) {
  return names.filter(raw => {
    const name = raw.replaceAll('$', '\\$'), has = expression => new RegExp(expression).test(text);
    return has(`(?<![\\w$.])${name}\\s*[(.]`) && !has(`\\b(?:function\\s*\\*?|class|const|let|var|as|import)\\s+${name}(?![\\w$])`)
      // In a list of imports, of parameters or of a destructuring; the only parameter of an arrow; a method.
      && !has(`[({[,]\\s*(?:\\.\\.\\.)?${name}\\s*[,)\\]}=]`) && !has(`(?<![\\w$.])${name}\\s*=>`) && !has(`(?<![\\w$.])${name}\\s*\\([^()]*\\)\\s*\\{`);
  });
}

test('the code is told from its texts', () => {
  assert.deepEqual(missing(code("import { b } from './x.js'; a(`c(${d({ e: 'j(' })}) c(`); b(); const e = /f(/.test(g); h(([i]) => i()); // c("), ['a', 'b', 'c', 'd', 'f', 'i', 'j']), ['a', 'd']);
});
test('every name taken from another module is imported', () => {
  const names = [...new Set([...modules.values()].flatMap(exported))];
  assert.ok(modules.size > 100 && names.length > 300, `${modules.size} modules, ${names.length} names`);
  assert.deepEqual([...modules].flatMap(([file, text]) => missing(text, names).map(name => file + ' : ' + name)), []);
});
