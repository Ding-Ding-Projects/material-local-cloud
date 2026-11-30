// A small Markdown renderer for the documentation site. It supports the subset the articles use:
// headings, paragraphs, lists (with one nested level), task lists, tables, fenced code, quotes,
// inline code, bold, italic and links. Everything is escaped first, so article text can never inject markup.
const escape = value => String(value).replace(/[&<>"']/g, c => ({'&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'}[c]));

export const slug = text => String(text).toLowerCase().replace(/<[^>]+>/g, '').replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 64) || 'section';

// options.resolve(href) returns {href, external} or null for an unavailable link.
export function render(source, {id, resolve}) {
  const used = new Map();
  const anchor = text => {
    const base = 'a-' + id + '-' + slug(text);
    const count = (used.get(base) || 0) + 1;
    used.set(base, count);
    return count === 1 ? base : base + '-' + count;
  };
  const inline = text => {
    const pieces = [];
    const stash = html => '\u0000' + (pieces.push(html) - 1) + '\u0000';
    let work = String(text).replace(/`([^`]+)`/g, (_, code) => stash('<code>' + escape(code) + '</code>'));
    work = work.replace(/\[([^\]]+)\]\(([^)\s]+)\)/g, (_, label, href) => {
      const target = resolve(href);
      const shown = escape(label);
      if (!target) return stash('<span class="muted">' + shown + ' (not part of this site)</span>');
      return stash('<a href="' + escape(target.href) + '"' + (target.external ? ' target="_blank" rel="noopener noreferrer"' : '') + '>' + shown + '</a>');
    });
    work = escape(work).replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>').replace(/(^|[^*\w])\*([^*\s][^*]*)\*(?!\w)/g, '$1<em>$2</em>');
    return work.replace(/\u0000(\d+)\u0000/g, (_, n) => pieces[Number(n)]);
  };
  const lines = String(source).replace(/\r\n/g, '\n').split('\n');
  const out = [];
  let i = 0;
  const startsBlock = line => /^(#{1,6} |```|> |\s*[-*] |\s*\d+\. |\|)/.test(line);
  while (i < lines.length) {
    const line = lines[i];
    if (!line.trim()) { i++; continue; }
    const fence = line.match(/^```(\w*)/);
    if (fence) {
      const body = [];
      i++;
      while (i < lines.length && !lines[i].startsWith('```')) body.push(lines[i++]);
      i++;
      out.push('<pre class="code"><code' + (fence[1] ? ' data-lang="' + escape(fence[1]) + '"' : '') + '>' + escape(body.join('\n')) + '</code></pre>');
      continue;
    }
    const heading = line.match(/^(#{1,6}) (.+)/);
    if (heading) {
      const level = Math.min(6, heading[1].length);
      out.push('<h' + level + ' id="' + anchor(heading[2]) + '">' + inline(heading[2]) + '</h' + level + '>');
      i++;
      continue;
    }
    if (line.startsWith('> ')) {
      const body = [];
      while (i < lines.length && lines[i].startsWith('>')) body.push(lines[i++].replace(/^>\s?/, ''));
      out.push('<blockquote>' + body.map(inline).join('<br>') + '</blockquote>');
      continue;
    }
    if (line.startsWith('|') && i + 1 < lines.length && /^\|?\s*:?-{2,}/.test(lines[i + 1])) {
      const cells = row => row.replace(/^\||\|\s*$/g, '').split(/(?<!\\)\|/).map(cell => cell.trim().replace(/\\\|/g, '|'));
      const head = cells(line);
      i += 2;
      const rows = [];
      while (i < lines.length && lines[i].startsWith('|')) rows.push(cells(lines[i++]));
      out.push('<div class="table-wrap"><table><thead><tr>' + head.map(c => '<th scope="col">' + inline(c) + '</th>').join('') + '</tr></thead><tbody>' +
        rows.map(r => '<tr>' + r.map(c => '<td>' + inline(c) + '</td>').join('') + '</tr>').join('') + '</tbody></table></div>');
      continue;
    }
    const list = line.match(/^(\s*)([-*]|\d+\.) (.*)/);
    if (list) {
      const ordered = /\d/.test(list[2]);
      const items = [];
      while (i < lines.length) {
        const match = lines[i].match(/^(\s*)([-*]|\d+\.) (.*)/);
        if (match && match[1].length <= list[1].length + 1) {
          items.push({text: match[3], children: []});
          i++;
          while (i < lines.length) {
            const nested = lines[i].match(/^(\s{2,})([-*]|\d+\.) (.*)/);
            if (nested && nested[1].length > list[1].length + 1) { items[items.length - 1].children.push(nested[3]); i++; } else break;
          }
        } else if (match === null && /^\s{2,}\S/.test(lines[i]) && items.length && !startsBlock(lines[i])) {
          items[items.length - 1].text += ' ' + lines[i].trim();
          i++;
        } else break;
      }
      const renderItem = item => {
        const task = item.text.match(/^\[([ xX])\] (.*)/);
        const body = task ? '<span class="task" aria-label="' + (task[1] === ' ' ? 'Not done' : 'Done') + '">' + (task[1] === ' ' ? '&#9744;' : '&#9745;') + '</span> ' + inline(task[2]) : inline(item.text);
        const children = item.children.length ? '<ul>' + item.children.map(c => '<li>' + inline(c) + '</li>').join('') + '</ul>' : '';
        return '<li>' + body + children + '</li>';
      };
      out.push((ordered ? '<ol>' : '<ul>') + items.map(renderItem).join('') + (ordered ? '</ol>' : '</ul>'));
      continue;
    }
    const paragraph = [];
    while (i < lines.length && lines[i].trim() && !startsBlock(lines[i])) paragraph.push(lines[i++].trim());
    if (!paragraph.length) { paragraph.push(lines[i++].trim()); }
    out.push('<p>' + inline(paragraph.join(' ')) + '</p>');
  }
  return out.join('\n');
}

export function plainText(html) {
  return html.replace(/<[^>]+>/g, ' ').replace(/&amp;/g, '&').replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&#39;/g, "'").replace(/\s+/g, ' ').trim();
}
