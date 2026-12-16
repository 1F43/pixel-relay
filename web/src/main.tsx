// Opens the image tools from the catalog.

import { useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { Card, Link, NavigationMenu, ThemeSwitch, type ColorTheme } from '@fae-suite/ui/controls';
import { CameraIcon, ChevronRightIcon, DocumentIcon, MoveIcon, ResetIcon, SettingsIcon, WindowIcon } from '@fae-suite/ui/visual';
import '@fae-suite/ui/styles.css';
import './theme.css';
import { persist, stored, tools } from './model';

const groups = [{ label: 'Browse tools', links: tools.map(tool => ({
  label: tool.title, href: `./classic.html#${tool.id}`, description: tool.description
})) }];
const icons = {compress:MoveIcon, resize:WindowIcon, convert:ResetIcon, background:DocumentIcon};
function Header({ route }: {route: string}) {
  const [theme, setTheme] = useState<ColorTheme>(() => stored('photo-batch-theme', 'light'));
  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    persist('photo-batch-theme', theme);
  }, [theme]);
  return <header className="site-header"><div className="shell header-row">
    <Link href="#tools" variant="quiet" underline="none" className="brand"><span className="brand-mark"><CameraIcon /></span>Pixel Relay</Link>
    <div className="site-nav">
      <div className="nav-pair">
        <Link href="#tools" className="nav-link" variant="quiet" underline="none" current={route.startsWith('tools') ? 'page' : false}>Tools</Link>
        <div className="tools-menu"><NavigationMenu ariaLabel="Tool shortcuts" groups={groups} align="start" openDelay={175} /></div>
      </div>
      <Link href="./classic.html#workflows" className="nav-link" variant="quiet" underline="none" current={route === 'workflows' ? 'page' : false}>Workflows</Link>
    </div>
    <div className="theme-button"><ThemeSwitch value={theme} onChange={setTheme} /></div>
  </div></header>;
}

function Home() {
  return <>
    <section className="tools-section" aria-labelledby="tools-heading">
      <div className="catalog-heading">
        <div><h1 id="tools-heading">Image tools</h1><p>Prepare images for the web, one file or a batch at a time.</p></div>
      </div>
      <div className="tool-grid">{tools.map(tool => {
        const Icon = icons[tool.id];
        return <Card key={tool.id} className={`tool-card ${tool.id}`} href={`./classic.html#${tool.id}`} label={tool.title}>
          <div className="tool-art" aria-hidden="true"><span className="art-image" /><span className="art-overlay" /></div>
          <span className="tool-icon"><Icon /></span>
          <div className="line"><h3>{tool.title}</h3><ChevronRightIcon /></div>
          <p>{tool.description}</p>
        </Card>;
      })}</div>
    </section>
    <div className="more-tools">
      <Card className="workflow-cta" href="./classic.html#workflows" label="Open workflows">
        <span className="tool-icon"><SettingsIcon /></span>
        <div><h2>Workflows</h2><p>Resize, crop and convert together. Save the settings for next time.</p></div>
        <ChevronRightIcon />
      </Card>
    </div>
  </>;
}
createRoot(document.getElementById('root')!).render(<div className="app-frame">
  <Header route="tools" /><main className="shell main"><Home /></main>
</div>);
