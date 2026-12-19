import * as vscode from 'vscode';
import { commands, ExtensionContext, languages, Range, TextDocument, Uri, window, workspace } from 'vscode';
import { RequestController } from './controllers/requestController';
import { SampleSignatureController } from './controllers/sampleSignatureController';
import { DiffController } from './controllers/diffController';
import { HttpCodeLensProvider } from './providers/httpCodeLensProvider'
import { RequestVariableHoverProvider } from './providers/requestVariableHoverProvider';
import * as os from 'os';

export function activate(context: vscode.ExtensionContext) {

	const log = vscode.window.createOutputChannel('CHttp Output');
    const requestController = new RequestController(context, log);
    const sampleSignatureController = new SampleSignatureController();
	const diffController = new DiffController(context);
	let sendRequest = vscode.commands.registerCommand('LaDeak-CHttp.sendRequest', ((document: TextDocument, range: Range) => requestController.run(range)));
    let sampleSignature = vscode.commands.registerCommand('LaDeak-CHttp.sampleSignature', ((document: TextDocument, range: Range) => sampleSignatureController.run(range)));
	let cancelRequest = vscode.commands.registerCommand('LaDeak-CHttp.cancelRequest', ((document: TextDocument, range: Range) => 
	{
		
		const cHttpModule = require(`./chttp-${os.platform()}-${os.arch()}/CHttpExtension.node`);
        cHttpModule.CHttpExt.cancel();
	}));
	let diff = vscode.commands.registerCommand('LaDeak-CHttp.diff', ((document: TextDocument, range: Range) => diffController.run(range)));

	const documentSelector = [
        { language: 'chttp', scheme: '*' }
    ];

	context.subscriptions.push(languages.registerCodeLensProvider(documentSelector, new HttpCodeLensProvider()));
	context.subscriptions.push(languages.registerHoverProvider(documentSelector, new RequestVariableHoverProvider()));
	context.subscriptions.push(sendRequest);
	context.subscriptions.push(sampleSignature);
	context.subscriptions.push(cancelRequest);
	context.subscriptions.push(diff);
    context.subscriptions.push(log);
    log.appendLine(`./chttp-${os.platform()}-${os.arch()}/CHttpExtension.node`);
	const cHttpModule = require(`./chttp-${os.platform()}-${os.arch()}/CHttpExtension.node`);
	cHttpModule.CHttpExt.setMsQuicPath(context.extensionPath);
}

// This method is called when your extension is deactivated
export function deactivate() { }
