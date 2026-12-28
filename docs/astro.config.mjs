// @ts-check
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';

export default defineConfig({
	site: 'https://fuseraft.ai',
	base: '/fuseraft-web',
	// Redirect targets don't get the base prepended; sources do.
	redirects: { '/guides/repl': '/fuseraft-web/guides/chat/' },
	integrations: [
		starlight({
			title: 'fuseraft Command',
			description: 'Assign the work, approve what matters: sessions, chats, approvals and remote daemons, with an account per person.',
			logo: { src: './src/assets/logo.svg' },
			favicon: '/favicon.svg',
			social: [{ icon: 'github', label: 'GitHub', href: 'https://github.com/fuseraft/fuseraft-web' }],
			editLink: { baseUrl: 'https://github.com/fuseraft/fuseraft-web/edit/main/docs/' },
			lastUpdated: true,
			customCss: ['./src/styles/custom.css'],
			sidebar: [
				{
					label: 'Start here',
					items: ['start/install', 'start/quickstart', 'guides/software-factory'],
				},
				{
					label: 'Guides',
					items: [
						'guides/accounts',
						'guides/audit',
						'guides/single-sign-on',
						'guides/sessions',
						'guides/outside-agents',
						'guides/chat',
						'guides/approvals',
						'guides/notifications',
						'guides/bots',
						'guides/crews',
						'guides/daemons',
						'guides/mcp-servers',
						'guides/more',
					],
				},
				{
					label: 'Deploying',
					items: ['deploy/service', 'deploy/public-server', 'deploy/container', 'deploy/reverse-proxy', 'deploy/restarts', 'deploy/backups', 'deploy/monitoring'],
				},
				{
					label: 'Reference',
					items: ['reference/config', 'reference/cli'],
				},
				{ label: 'Security', link: '/security/' },
				{ label: 'How fuseraft Command works', link: '/design/' },
			],
		}),
	],
});
