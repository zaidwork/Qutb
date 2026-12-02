import React from 'react';

interface ZaidMarkdownViewProps {
  text: string;
}

const INLINE_TOKEN_RE =
  /(`[^`\r\n]+`|\[[^[\]\r\n]+\]\(https:\/\/[^)\s]+\)|https:\/\/[^\s<>()[\]"']+|\*\*[^*]+?\*\*|\*[^*\r\n]+?\*|\d[\d,]*(?:\.\d+)?\s*₪|₪\s*\d[\d,]*(?:\.\d+)?|\b\d{4}-\d{2}-\d{2}\b)/g;

function renderInlineNodes(raw: string, keyPrefix: string): React.ReactNode[] {
  const nodes: React.ReactNode[] = [];
  let lastIndex = 0;
  let match: RegExpExecArray | null;
  let idx = 0;
  INLINE_TOKEN_RE.lastIndex = 0;

  while ((match = INLINE_TOKEN_RE.exec(raw)) !== null) {
    if (match.index > lastIndex) {
      nodes.push(raw.slice(lastIndex, match.index));
    }
    const token = match[0];
    const k = `${keyPrefix}_${idx++}`;

    if (token.startsWith('`') && token.endsWith('`')) {
      nodes.push(
        <code key={k} className="zaid-inline-code">
          {token.slice(1, -1)}
        </code>
      );
    } else if (token.startsWith('[')) {
      const m = /^\[([^\[\]\r\n]+)\]\((https:\/\/[^)\s]+)\)$/i.exec(token);
      if (m) {
        const label = m[1].trim();
        const url = m[2];
        const isWa = url.includes('whatsapp.com') || url.includes('wa.me');
        nodes.push(
          <a
            key={k}
            href={url}
            target="_blank"
            rel="noopener noreferrer"
            className={isWa ? 'zaid-wa-pill' : 'zaid-link-pill'}
          >
            {isWa ? `💬 ${label}` : `🔗 ${label}`}
          </a>
        );
      } else {
        nodes.push(token);
      }
    } else if (/^https:\/\//i.test(token)) {
      const trimmedUrl = token.replace(/[.,;،؛!]+$/, '');
      const trailing = token.slice(trimmedUrl.length);
      const isWa = trimmedUrl.includes('whatsapp.com') || trimmedUrl.includes('wa.me');
      nodes.push(
        <React.Fragment key={k}>
          <a
            href={trimmedUrl}
            target="_blank"
            rel="noopener noreferrer"
            className={isWa ? 'zaid-wa-pill' : 'zaid-link-pill'}
          >
            {isWa ? '💬 فتح محادثة واتساب' : '🔗 فتح الرابط'}
          </a>
          {trailing}
        </React.Fragment>
      );
    } else if (token.startsWith('**') && token.endsWith('**')) {
      nodes.push(<strong key={k}>{token.slice(2, -2)}</strong>);
    } else if (token.startsWith('*') && token.endsWith('*')) {
      nodes.push(<em key={k}>{token.slice(1, -1)}</em>);
    } else {
      nodes.push(
        <span key={k} className="zaid-ltr-token" dir="ltr">
          {token}
        </span>
      );
    }

    lastIndex = match.index + token.length;
  }

  if (lastIndex < raw.length) {
    nodes.push(raw.slice(lastIndex));
  }
  return nodes;
}

function isTableDividerLine(line: string): boolean {
  const clean = line.trim();
  if (!clean.includes('|')) return false;
  const cells = clean
    .replace(/^\|/, '')
    .replace(/\|$/, '')
    .split('|')
    .map((c) => c.trim());
  return cells.length >= 2 && cells.every((c) => /^:?[-–—]{2,}:?$/.test(c));
}

function splitTableRow(line: string): string[] {
  return line
    .trim()
    .replace(/^\|/, '')
    .replace(/\|$/, '')
    .split('|')
    .map((c) => c.trim());
}

export function ZaidMarkdownView({ text }: ZaidMarkdownViewProps) {
  const lines = String(text ?? '').replace(/\r\n/g, '\n').split('\n');
  const blocks: React.ReactNode[] = [];
  let i = 0;
  let bIdx = 0;

  while (i < lines.length) {
    const line = lines[i];
    const trimmed = line.trim();

    if (!trimmed) {
      i++;
      continue;
    }

    if (trimmed.startsWith('```')) {
      const codeLines: string[] = [];
      i++;
      while (i < lines.length && !lines[i].trim().startsWith('```')) {
        codeLines.push(lines[i]);
        i++;
      }
      if (i < lines.length) i++;
      blocks.push(
        <pre key={`code_${bIdx++}`} className="zaid-code-block dir-ltr">
          <code>{codeLines.join('\n')}</code>
        </pre>
      );
      continue;
    }

    if (/^(?:-{3,}|\*{3,}|={3,}|─{3,})$/.test(trimmed)) {
      blocks.push(<hr key={`hr_${bIdx++}`} className="zaid-md-hr" />);
      i++;
      continue;
    }

    if (trimmed.includes('|') && i + 1 < lines.length && isTableDividerLine(lines[i + 1])) {
      const headers = splitTableRow(line);
      i += 2;
      const rows: string[][] = [];
      while (i < lines.length && lines[i].trim().includes('|') && !isTableDividerLine(lines[i])) {
        rows.push(splitTableRow(lines[i]));
        i++;
      }
      blocks.push(
        <div key={`tbl_${bIdx++}`} className="zaid-md-table-wrap">
          <table className="zaid-md-table">
            <thead>
              <tr>
                {headers.map((h, hIdx) => (
                  <th key={hIdx}>{renderInlineNodes(h, `th_${bIdx}_${hIdx}`)}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {rows.map((r, rIdx) => (
                <tr key={rIdx}>
                  {headers.map((_, cIdx) => (
                    <td key={cIdx}>{renderInlineNodes(r[cIdx] ?? '', `td_${bIdx}_${rIdx}_${cIdx}`)}</td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      );
      continue;
    }

    const headingMatch = /^(#{1,4})\s+(.+)$/.exec(trimmed);
    if (headingMatch) {
      const level = headingMatch[1].length;
      const content = renderInlineNodes(headingMatch[2], `hd_${bIdx}`);
      if (level <= 2) blocks.push(<h4 key={`hd_${bIdx++}`} className="zaid-md-h1">{content}</h4>);
      else blocks.push(<h5 key={`hd_${bIdx++}`} className="zaid-md-h2">{content}</h5>);
      i++;
      continue;
    }

    if (trimmed.startsWith('>')) {
      const quoteLines: string[] = [];
      while (i < lines.length && lines[i].trim().startsWith('>')) {
        quoteLines.push(lines[i].trim().replace(/^>\s?/, ''));
        i++;
      }
      blocks.push(
        <blockquote key={`bq_${bIdx++}`} className="zaid-md-quote">
          {quoteLines.map((ql, qi) => (
            <div key={qi}>{renderInlineNodes(ql, `bq_${bIdx}_${qi}`)}</div>
          ))}
        </blockquote>
      );
      continue;
    }

    if (/^(?:[-*•])\s+/.test(trimmed)) {
      const items: string[] = [];
      while (i < lines.length && /^(?:[-*•])\s+/.test(lines[i].trim())) {
        items.push(lines[i].trim().replace(/^(?:[-*•])\s+/, ''));
        i++;
      }
      blocks.push(
        <ul key={`ul_${bIdx++}`} className="zaid-md-list">
          {items.map((it, ii) => (
            <li key={ii}>{renderInlineNodes(it, `ul_${bIdx}_${ii}`)}</li>
          ))}
        </ul>
      );
      continue;
    }

    if (/^\d+[.)]\s+/.test(trimmed)) {
      const items: string[] = [];
      while (i < lines.length && /^\d+[.)]\s+/.test(lines[i].trim())) {
        items.push(lines[i].trim().replace(/^\d+[.)]\s+/, ''));
        i++;
      }
      blocks.push(
        <ol key={`ol_${bIdx++}`} className="zaid-md-list">
          {items.map((it, ii) => (
            <li key={ii}>{renderInlineNodes(it, `ol_${bIdx}_${ii}`)}</li>
          ))}
        </ol>
      );
      continue;
    }

    const paraLines: string[] = [];
    while (
      i < lines.length &&
      lines[i].trim() &&
      !lines[i].trim().startsWith('```') &&
      !/^(#{1,4})\s+/.test(lines[i].trim()) &&
      !lines[i].trim().startsWith('>') &&
      !/^(?:[-*•])\s+/.test(lines[i].trim()) &&
      !/^\d+[.)]\s+/.test(lines[i].trim())
    ) {
      if (lines[i].trim().includes('|') && i + 1 < lines.length && isTableDividerLine(lines[i + 1])) break;
      paraLines.push(lines[i].trim());
      i++;
    }
    blocks.push(
      <p key={`p_${bIdx++}`} className="zaid-md-p">
        {paraLines.map((pl, pi) => (
          <React.Fragment key={pi}>
            {pi > 0 && <br />}
            {renderInlineNodes(pl, `p_${bIdx}_${pi}`)}
          </React.Fragment>
        ))}
      </p>
    );
  }

  return <div className="zaid-md-root">{blocks}</div>;
}
