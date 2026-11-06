import { useEffect, useState } from 'react';
import type { ReactNode } from 'react';
import { request } from './api';
import type { Capability } from './capabilities';

type EvaluationReport = {
  targetVersion: string;
  rows: { query: string; output: string; scores: { name: string; value: number }[] }[];
};

type HostedTracingReport = {
  source: string;
  probeId: string;
  traceId: string;
  spanId: string;
  spanName: string;
  createdAtUtc: string;
  observedAtUtc: string;
};

type IdentityRoutineReport = {
  targetAgent: string;
  targetVersionSnapshot: string;
  scheduledAtUtc: string;
  runId: string;
  responseId?: string | null;
  output: string;
};

function Report<T>({ capability, path, summary, render }:
  { capability: Capability; path: string; summary: string; render: (report: T) => ReactNode }) {
  const [report, setReport] = useState<T | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    request<T>(path).then(setReport).catch(error => setError(error.message));
  }, [path]);

  return (
    <section className="conversation" aria-labelledby="report-title">
      <header className="conversation-header">
        <div>
          <div className="eyebrow">READ-ONLY REPORT</div>
          <h2 id="report-title">{capability.name}</h2>
        </div>
        {capability.preview && <span className="preview-badge">Preview</span>}
      </header>
      <p className="conversation-description">{capability.description}</p>
      <p className="evaluation-summary">{summary}</p>
      {error && <div className="error-box" role="alert">{error}</div>}
      {!report && !error && <p className="loading-label" role="status"><span className="loader" aria-hidden="true" />Loading report…</p>}
      {report && render(report)}
    </section>
  );
}

export function Evaluation({ capability }: { capability: Capability }) {
  return (
    <Report<EvaluationReport> capability={capability} path="/api/evaluation"
      summary="One fixed synthetic batch evaluated by Foundry. Viewing this report does not run an evaluation."
      render={report => <>
        <p className="evaluation-summary">Target version {report.targetVersion} · {report.rows.length} queries</p>
        <div className="evaluation-results">
          {report.rows.map((row, index) => (
            <article className="evaluation-row" key={index}>
              <h3>Query {index + 1}</h3>
              <dl><dt>Query</dt><dd>{row.query}</dd><dt>Output</dt><dd>{row.output}</dd></dl>
              <div className="evaluation-scores">
                {row.scores.map(score => <span className="evaluation-score" key={score.name}>{score.name}<strong>{score.value}</strong></span>)}
              </div>
            </article>
          ))}
        </div>
      </>} />
  );
}

export function HostedTracing({ capability }: { capability: Capability }) {
  return (
    <Report<HostedTracingReport> capability={capability} path="/api/hosted-tracing"
      summary="A synthetic span emitted by hosted agent code, read back from Application Insights."
      render={report => (
        <article className="evaluation-row">
          <dl>
            <dt>Source</dt><dd>{report.source}</dd>
            <dt>Span name</dt><dd>{report.spanName}</dd>
            <dt>Probe ID</dt><dd>{report.probeId}</dd>
            <dt>Trace ID</dt><dd>{report.traceId}</dd>
            <dt>Span ID</dt><dd>{report.spanId}</dd>
            <dt>Created (UTC)</dt><dd>{report.createdAtUtc}</dd>
            <dt>Observed (UTC)</dt><dd>{report.observedAtUtc}</dd>
          </dl>
        </article>
      )} />
  );
}

export function IdentityRoutine({ capability }: { capability: Capability }) {
  return (
    <Report<IdentityRoutineReport> capability={capability} path="/api/identity-routine"
      summary="One nonrecurring routine ran the prompt agent. Viewing this report does not schedule a run."
      render={report => (
        <article className="evaluation-row">
          <dl>
            <dt>Target agent</dt><dd>{report.targetAgent}</dd>
            <dt>Target version snapshot</dt><dd>{report.targetVersionSnapshot}</dd>
            <dt>Scheduled (UTC)</dt><dd>{report.scheduledAtUtc}</dd>
            <dt>Run ID</dt><dd>{report.runId}</dd>
            {report.responseId && <><dt>Response ID</dt><dd>{report.responseId}</dd></>}
            <dt>Output</dt><dd>{report.output}</dd>
          </dl>
        </article>
      )} />
  );
}
