import Markdown from 'react-markdown';
import remarkGfm from 'remark-gfm';

export default function MarkdownReport({ content }: { content: string }) {
  return (
    <article className="markdown-report artifact-preview-box">
      <Markdown skipHtml remarkPlugins={[remarkGfm]} components={{
        img: ({ alt }) => <span>[Image: {alt || 'not loaded'}]</span>,
        a: ({ href, children }) => href && /^https?:\/\//i.test(href)
          ? <a href={href} target="_blank" rel="noopener noreferrer">{children}</a> : <>{children}</>,
      }}>
        {content}
      </Markdown>
    </article>
  );
}
