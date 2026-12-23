# GitReader

軽量なGitローカルリポジトリ参照ライブラリ

![GitReader](Images/GitReader.100.png)

# Status

[![Project Status: Active – The project has reached a stable, usable state and is being actively developed.](https://www.repostatus.org/badges/latest/active.svg)](https://www.repostatus.org/#active)
[![NuGet GitReader](https://img.shields.io/nuget/v/GitReader.svg?style=flat)](https://www.nuget.org/packages/GitReader)
[![NuGet GitReader.Fetch](https://img.shields.io/nuget/v/GitReader.Fetch.svg?style=flat)](https://www.nuget.org/packages/GitReader.Fetch)

----

[(English language is here)](https://github.com/kekyo/GitReader)

## これは何?

.NETでGitのローカルリポジトリの情報にアクセスしたいと考えたことはありますか？
ブランチの探索やタグ、コミットの日付や貢献者の情報の取得、そしてコミットのディレクトリ構造やファイルの読み取りなど。

GitReaderは、幅広い.NET環境に対応し、マネージドコードだけで書かれた、Gitローカルリポジトリ参照ライブラリです。
軽量で、簡潔で使いやすいインターフェイスを持ち、他のライブラリに依存せず、ネイティブのライブラリも含んでいません。
どんな環境にも対応できるようにしました。

コードの例:

```csharp
using GitReader;
using GitReader.Structures;

// リポジトリをオープン (高レベルインターフェイスを使用)
using var repository =
    await Repository.Factory.OpenStructureAsync(
        "/home/kekyo/Projects/YourOwnLocalGitRepo");

// HEADが存在すれば
if (repository.Head is { } head)
{
    Console.WriteLine($"Name: {head.Name}");

    // HEADのコミットを得る
    var commit = await head.GetHeadCommitAsync();

    Console.WriteLine($"Hash: {commit.Hash}");
    Console.WriteLine($"Author: {commit.Author}");
    Console.WriteLine($"Committer: {commit.Committer}");
    Console.WriteLine($"Subject: {commit.Subject}");
    Console.WriteLine($"Body: {commit.Body}");
}
```

以下のような特徴があります:

* Gitのブランチ、タグ、コミットに関する情報を取得できます。
* ブランチツリーの探索が可能です。
* 読み取り専用インターフェイスで、イミュータビリティを実現。
* 高レベルとプリミティブの、両方のインターフェイスが用意されています。
* 完全な非同期処理と非同期インターフェイス。
* 100%マネージドコードのみ。BCLとその準拠ライブラリ以外の外部ライブラリに依存しない。
* .NET標準のdeflate実装を使用した、信頼性の高いzlib解凍。
* Git 3の 'reftable' 形式のリポジトリにも対応。
* 簡易cloneを実現する、 `GitReader.Fetch` も使用可能。

このライブラリは、[RelaxVersioner](https://github.com/kekyo/CenterCLR.RelaxVersioner) が依存していた
`libgit2sharp` を置き換えるために、フルスクラッチで設計されました。
主に、Gitリポジトリからコミット情報を簡単に抽出する目的に適しています。

### 対応する.NETプラットフォーム

* .NET 5.0 or upper
* .NET Core 3.1 to 2.0
* .NET Standard 2.1 to 1.6
* .NET Framework 4.8.1 to 3.5

注意: 全てのターゲットフレームワークのバリエーションは、最新のもののみテストされています。

----

## 使い方

NuGetの [GitReader](https://www.nuget.org/packages/GitReader) をインストールします。

GitReaderには、高レベルインターフェースとプリミティブインターフェースがあります。

* 高レベルインターフェースは、Gitリポジトリを抽象化したインターフェースです。
  Gitの内部構造を知らなくても容易に扱えます。ブランチ、タグ、コミット情報の取得や、ファイル(Blob)の読み取りが簡単です。
* プリミティブインターフェースは、Gitリポジトリの内部構造を、ほぼそのまま公開するインターフェースです。
  Gitの内部構造を知っていれば扱いやすく、非同期処理で高性能を発揮します。

### サンプルコード

総合的なサンプルコードは、 [サンプルディレクトリ](./samples) に存在します。
以下では、最小のコード断片を示します。

----

## サンプルコード (高レベルインターフェイス)

高レベルインターフェイスは、コミットに紐づく多くの情報が自動的に読み取られることで、簡単に参照する事が出来ます。

### 現在のHEADの情報を取得

```csharp
using GitReader;
using GitReader.Structures;

using StructuredRepository repository =
    await Repository.Factory.OpenStructureAsync(
        "/home/kekyo/Projects/YourOwnLocalGitRepo");

// 現在のHEADが見つかった
if (repository.Head is Branch head)
{
    Console.WriteLine($"Name: {head.Name}");

    // このHEADが指すコミットを得る
    Commit commit = await head.GetHeadCommitAsync();

    Console.WriteLine($"Hash: {commit.Hash}");
    Console.WriteLine($"Author: {commit.Author}");
    Console.WriteLine($"Committer: {commit.Committer}");
    Console.WriteLine($"Subject: {commit.Subject}");
    Console.WriteLine($"Body: {commit.Body}");
}
```

### 指定されたコミットの情報を直接取得

```csharp
if (await repository.GetCommitAsync(
    "1205dc34ce48bda28fc543daaf9525a9bb6e6d10") is Commit commit)
{
    Console.WriteLine($"Hash: {commit.Hash}");
    Console.WriteLine($"Author: {commit.Author}");
    Console.WriteLine($"Committer: {commit.Committer}");
    Console.WriteLine($"Subject: {commit.Subject}");
    Console.WriteLine($"Body: {commit.Body}");
}
```

### 指定されたブランチの情報を取得

```csharp
Branch branch = repository.Branches["develop"];

Console.WriteLine($"Name: {branch.Name}");
Console.WriteLine($"IsRemote: {branch.IsRemote}");

Commit commit = await branch.GetHeadCommitAsync();

Console.WriteLine($"Hash: {commit.Hash}");
Console.WriteLine($"Author: {commit.Author}");
Console.WriteLine($"Committer: {commit.Committer}");
Console.WriteLine($"Subject: {commit.Subject}");
Console.WriteLine($"Body: {commit.Body}");
```

同じ名前を持つ、異なる参照のブランチが存在する可能性がある場合は、`Branches` の代わりに `BranchesAll` を使います。
`Branches` を使うと、同名の全てのブランチから得られる最初のブランチのみが得られます。

### 指定されたタグの情報を取得

```csharp
Tag tag = repository.Tags["1.2.3"];

Console.WriteLine($"Name: {tag.Name}");
Console.WriteLine($"Type: {tag.Type}");
Console.WriteLine($"ObjectHash: {tag.ObjectHash}");

// アノテーションが存在すれば
if (tag.HasAnnotation)
{
    // タグのアノテーションを取得
    Annotation annotation = await tag.GetAnnotationAsync();

    Console.WriteLine($"Tagger: {annotation.Tagger}");
    Console.WriteLine($"Message: {annotation.Message}");
}

// コミットタグなら
if (tag.Type == ObjectTypes.Commit)
{
    // タグが示すコミットを取得
    Commit commit = await tag.GetCommitAsync();

    // ...
}
```

### 指定されたコミットに紐づくブランチやタグの情報を取得

```csharp
if (await repository.GetCommitAsync(
    "1205dc34ce48bda28fc543daaf9525a9bb6e6d10") is Commit commit)
{
    // ReadOnlyArray<T>クラスは、内部の配列を保護するために使用されます。
    // 使用方法はList<T>のような一般的なコレクションと同じです。
    ReadOnlyArray<Branch> branches = commit.Branches;
    ReadOnlyArray<Tag> tags = commit.Tags;

    // ...
}
```

### このリポジトリのブランチ群の情報を取得

```csharp
foreach (Branch branch in repository.Branches.Values)
{
    Console.WriteLine($"Name: {branch.Name}");
    Console.WriteLine($"IsRemote: {branch.IsRemote}");

    Commit commit = await branch.GetHeadCommitAsync();

    Console.WriteLine($"Hash: {commit.Hash}");
    Console.WriteLine($"Author: {commit.Author}");
    Console.WriteLine($"Committer: {commit.Committer}");
    Console.WriteLine($"Subject: {commit.Subject}");
    Console.WriteLine($"Body: {commit.Body}");
}
```

### このリポジトリのタグ群の情報を取得

```csharp
foreach (Tag tag in repository.Tags.Values)
{
    Console.WriteLine($"Name: {tag.Name}");
    Console.WriteLine($"Type: {tag.Type}");
    Console.WriteLine($"ObjectHash: {tag.ObjectHash}");
}
```

### このリポジトリのスタッシュ群の情報を取得

```csharp
foreach (Stash stash in repository.Stashes)
{
    Console.WriteLine($"Commit: {stash.Hash}");
    Console.WriteLine($"Committer: {stash.Committer}");
    Console.WriteLine($"Message: {stash.Message}");
}
```

### 指定されたコミットの親コミット群を取得

```csharp
if (await repository.GetCommitAsync(
    "6961a50ef3ad4e43ed9774daffd8457d32cf5e75") is Commit commit)
{
    Commit[] parents = await commit.GetParentCommitsAsync();

    foreach (Commit parent in parents)
    {
        Console.WriteLine($"Hash: {parent.Hash}");
        Console.WriteLine($"Author: {parent.Author}");
        Console.WriteLine($"Committer: {parent.Committer}");
        Console.WriteLine($"Subject: {parent.Subject}");
        Console.WriteLine($"Body: {parent.Body}");
    }
}
```

### 指定されたコミットのツリー情報を取得

ツリー情報とは、コミットをチェックアウトしたときに配置される、ディレクトリ群とファイル群のツリー構造の事です。
ここで示すコードでは、実際にチェックアウトする訳ではなく、これらの構造を情報として読み取ります。

```csharp
if (await repository.GetCommitAsync(
    "6961a50ef3ad4e43ed9774daffd8457d32cf5e75") is Commit commit)
{
    TreeRoot treeRoot = await commit.GetTreeRootAsync();
    Console.WriteLine($"Tree: {treeRoot.Hash}");
    Console.WriteLine($"Commit: {treeRoot.CommitHash}");

    foreach (TreeEntry entry in treeRoot.Children)
    {
        Console.WriteLine($"Hash: {entry.Hash}");
        Console.WriteLine($"Name: {entry.Name}");
        Console.WriteLine($"Modes: {entry.Modes}");
    }
}
```

### コミット内のファイル(Blob)の読み取り

```csharp
if (await repository.GetCommitAsync(
    "6961a50ef3ad4e43ed9774daffd8457d32cf5e75") is Commit commit)
{
    TreeRoot treeRoot = await commit.GetTreeRootAsync();

    foreach (TreeEntry entry in treeRoot.Children)
    {
        // Blobの場合はインスタンスの型が`TreeBlobEntry`です
        if (entry is TreeBlobEntry blob)
        {
            using var stream = await blob.OpenBlobAsync();

            // (Blobにアクセスすることができます...)
        }
    }
}
```

### コミット内のサブモジュールの読み取り

サブモジュールへの参照を識別することも出来ます。
但し、サブモジュール内の情報を参照する場合は、新たにリポジトリをオープンすることになります。
これを実現するのが、 `OpenSubModuleAsync()` です。

```csharp
if (await repository.GetCommitAsync(
    "6961a50ef3ad4e43ed9774daffd8457d32cf5e75") is Commit commit)
{
    TreeRoot treeRoot = await commit.GetTreeRootAsync();

    foreach (TreeEntry entry in treeRoot.Children)
    {
        // サブモジュールの場合はインスタンスの型が`TreeSubModuleEntry`です
        if (entry is TreeSubModuleEntry subModule)
        {
            // サブモジュールリポジトリをオープンします
            using var subModuleRepository = await subModule.OpenSubModuleAsync();

            // 元のリポジトリで指定されているコミットを参照して取得します
            if (await subModuleRepository.GetCommitAsync(
                subModule.Hash) is Commit subModuleCommit)
            {
                // ...
            }
        }
    }
}
```

### コミットのプライマリ親コミットを再帰的に取得

Gitのコミットは、複数の親コミットを持つ事があります。
これはマージコミットで発生し、全ての親コミットへのリンクが存在します。
最初の親コミットの事を「プライマリコミット」と呼び、リポジトリの最初のコミット以外には必ず存在します。

プライマリコミットを取得する場合は、 `GetPrimaryParentCommitAsync()` を、
全ての親コミットへのリンクを取得する場合は、`GetParentCommitsAsync()` を使用します。

注意する点として、コミットの親子関係（ブランチとマージによって発生する）は、
常に「子」から「親」方向への一方向として表現されます。
これは高レベルインターフェイスでも同様で、親から子を参照するためのインターフェイスはありません。
そのため、このような探索を行いたい場合は、自力で逆方向のリンクを構築する必要があります。

以下の例では、子コミットから親コミットを再帰的に探索します。

```csharp
Branch branch = repository.Branches["develop"];

Console.WriteLine($"Name: {branch.Name}");
Console.WriteLine($"IsRemote: {branch.IsRemote}");

Commit? current = await branch.GetHeadCommitAsync();

// 親コミットが存在する限り続ける
while (current != null)
{
    Console.WriteLine($"Hash: {current.Hash}");
    Console.WriteLine($"Author: {current.Author}");
    Console.WriteLine($"Committer: {current.Committer}");
    Console.WriteLine($"Subject: {current.Subject}");
    Console.WriteLine($"Body: {current.Body}");

    // プライマリ親コミットを取得
    current = await current.GetPrimaryParentCommitAsync();
}
```

### ワークツリー情報を取得

```csharp
// リポジトリが管理する全てのワークツリーを取得
ReadOnlyArray<Worktree> worktrees = await repository.GetWorktreesAsync();

foreach (Worktree worktree in worktrees)
{
    Console.WriteLine($"Name: {worktree.Name}");
    Console.WriteLine($"Path: {worktree.Path}");
    Console.WriteLine($"IsMain: {worktree.IsMain}");
    Console.WriteLine($"Status: {worktree.Status}");
    Console.WriteLine($"Branch: {worktree.Branch ?? "(detached)"}");
    Console.WriteLine($"Head: {worktree.Head?.ToString() ?? "(none)"}");
}
```

### ワーキングディレクトリの状態を取得

GitReaderの他の機能はワーキングディレクトリの状態を読み取りませんが、この機能はワーキングディレクトリとリポジトリ内のメタデータとの統合を行います。従って、".gitignore"ファイルの内容も反映させた状態を取得できます。

```csharp
// 現在のワーキングディレクトリの状態を取得 (".gitignore" の定義も反映される)
WorkingDirectoryStatus status =
    await repository.GetWorkingDirectoryStatusAsync();

// ステージングされたファイルを取得
foreach (var entry in status.StagedFiles)
{
    Console.WriteLine($"Staged: {entry.Path}");
}

// ステージングされていないファイルを取得
foreach (var entry in status.UnstagedFiles)
{
    Console.WriteLine($"Unstaged: {entry.Path}");
}

// 追跡されていないファイルを取得
foreach (var entry in status.UntrackedFiles)
{
    Console.WriteLine($"Untracked: {entry.Path}");
}

// グロブフィルタでオーバーライドしてワーキングディレクトリの状態を取得
var globFilter = Glob.CreateExcludeFilter("*.log", "*.tmp", "bin/", "obj/");
WorkingDirectoryStatus filteredStatus =
    await repository.GetWorkingDirectoryStatusAsync(globFilter);

// フィルタが適用されたファイルを表示
foreach (var entry in filteredStatus.UntrackedFiles)
{
    Console.WriteLine($"Filtered Untracked: {entry.Path}");
}
```

グロブオーバーライドフィルタは、".gitignore"などのフィルタの評価後に適用されます。
従って、".gitignore"で定義されたルールを、否定条件で無視させることもできます。

----

## サンプルコード (プリミティブインターフェイス)

ハイレベルインターフェイスは、内部でこれらのプリミティブインターフェイスを使用して実装しています。
全ての例を網羅していないため、情報が必要であればGitReaderのコードを参照する事をお勧めします。

### 現在のHEADの情報を取得

```csharp
using GitReader;
using GitReader.Primitive;

using PrimitiveRepository repository =
    await Repository.Factory.OpenPrimitiveAsync(
        "/home/kekyo/Projects/YourOwnLocalGitRepo");

if (await repository.GetCurrentHeadReferenceAsync() is PrimitiveReference head)
{
    if (await repository.GetCommitAsync(head) is PrimitiveCommit commit)
    {
        Console.WriteLine($"Hash: {commit.Hash}");
        Console.WriteLine($"Author: {commit.Author}");
        Console.WriteLine($"Committer: {commit.Committer}");
        Console.WriteLine($"Message: {commit.Message}");
    }
}
```

### 指定されたコミットの情報を直接取得

```csharp
if (await repository.GetCommitAsync(
    "1205dc34ce48bda28fc543daaf9525a9bb6e6d10") is PrimitiveCommit commit)
{
    Console.WriteLine($"Hash: {commit.Hash}");
    Console.WriteLine($"Author: {commit.Author}");
    Console.WriteLine($"Committer: {commit.Committer}");
    Console.WriteLine($"Message: {commit.Message}");
}
```

### 指定されたブランチの情報を取得

```csharp
PrimitiveReference head = await repository.GetBranchHeadReferenceAsync("develop");

if (await repository.GetCommitAsync(head) is PrimitiveCommit commit)
{
    Console.WriteLine($"Hash: {commit.Hash}");
    Console.WriteLine($"Author: {commit.Author}");
    Console.WriteLine($"Committer: {commit.Committer}");
    Console.WriteLine($"Message: {commit.Message}");
}
```

### このリポジトリのブランチ群の情報を取得

```csharp
PrimitiveReference[] branches = await repository.GetBranchHeadReferencesAsync();

foreach (PrimitiveReference branch in branches)
{
    Console.WriteLine($"Name: {branch.Name}");
    Console.WriteLine($"Commit: {branch.Target}");
}
```

### このリポジトリのリモートブランチ群の情報を取得

```csharp
PrimitiveReference[] branches = await repository.GetRemoteBranchHeadReferencesAsync();

foreach (PrimitiveReference branch in branches)
{
    Console.WriteLine($"Name: {branch.Name}");
    Console.WriteLine($"Commit: {branch.Target}");
}
```

### このリポジトリのタグ群の情報を取得

```csharp
PrimitiveTagReference[] tagReferences = await repository.GetTagReferencesAsync();

foreach (PrimitiveTagReference tagReference in tagReferences)
{
    PrimitiveTag tag = await repository.GetTagAsync(tagReference);

    Console.WriteLine($"Hash: {tag.Hash}");
    Console.WriteLine($"Type: {tag.Type}");
    Console.WriteLine($"Name: {tag.Name}");
    Console.WriteLine($"Tagger: {tag.Tagger}");
    Console.WriteLine($"Message: {tag.Message}");
}
```

### 指定されたコミットのツリー情報を取得

```csharp
if (await repository.GetCommitAsync(
    "1205dc34ce48bda28fc543daaf9525a9bb6e6d10") is PrimitiveCommit commit)
{
    PrimitiveTree tree = await repository.GetTreeAsync(commit.TreeRoot);

    foreach (PrimitiveTreeEntry child in tree.Children)
    {
        Console.WriteLine($"Hash: {child.Hash}");
        Console.WriteLine($"Name: {child.Name}");
        Console.WriteLine($"Modes: {child.Modes}");
    }
}
```

### コミット内のファイル(Blob)の読み取り

```csharp
if (await repository.GetCommitAsync(
    "1205dc34ce48bda28fc543daaf9525a9bb6e6d10") is PrimitiveCommit commit)
{
    PrimitiveTree tree = await repository.GetTreeAsync(commit.TreeRoot);

    foreach (PrimitiveTreeEntry child in tree.Children)
    {
        if (child.SpecialModes == PrimitiveSpecialModes.Blob)
        {
            using var stream = await repository.OpenBlobAsync(child.Hash);

            // (You can access the blob...)
        }
    }
}
```

### コミット内のサブモジュールの読み取り

```csharp
if (await repository.GetCommitAsync(
    "1205dc34ce48bda28fc543daaf9525a9bb6e6d10") is PrimitiveCommit commit)
{
    PrimitiveTree tree = await repository.GetTreeAsync(commit.TreeRoot);

    foreach (PrimitiveTreeEntry child in tree.Children)
    {
        // このツリーエントリがサブモジュールの場合
        if (child.SpecialModes == PrimitiveSpecialModes.SubModule)
        {
            // 引数には「ツリーパス」が必要です。
            // これは、このエントリに至るまでの、リポジトリルートからの全てのパス列です。
            using var subModuleRepository = await repository.OpenSubModuleAsync(
                new[] { child });

            if (await subModuleRepository.GetCommitAsync(
                child.Hash) is PrimitiveCommit subModuleCommit)
            {
                // ...
            }
        }
    }
}
```

### コミットのプライマリ親コミットを再帰的に取得

```csharp
if (await repository.GetCommitAsync(
    "1205dc34ce48bda28fc543daaf9525a9bb6e6d10") is PrimitiveCommit commit)
{
    while (true)
    {
        Console.WriteLine($"Hash: {commit.Hash}");
        Console.WriteLine($"Author: {commit.Author}");
        Console.WriteLine($"Committer: {commit.Committer}");
        Console.WriteLine($"Message: {commit.Message}");

        // 親コミットがなければ終了
        if (commit.Parents.Count == 0)
        {
            break;
        }

        // プライマリ親コミットを取得
        Hash primary = commit.Parents[0];
        if (await repository.GetCommitAsync(primary) is not PrimitiveCommit parent)
        {
            throw new Exception();
        }

        commit = parent;
    }
}
```
  
----

## GitReader.Fetch でリモートリポジトリを取得

NuGetパッケージ [GitReader.Fetch](https://www.nuget.org/packages/GitReader.Fetch) を追加すると、Gitコマンドを使わずにHTTP/HTTPS経由でリポジトリをクローンできます。
接続先にはGitプロトコルv2に対応したSmart HTTPサーバーが必要です。クローン先にはまだ存在しないディレクトリを指定します。

```csharp
using System;
using GitReader;
using GitReader.Fetch;

var url = new Uri("https://github.com/kekyo/GitReader.git");
var path = "./GitReader-clone";
using var repository = await Repository.Factory.CloneStructureAsync(url, path);
Console.WriteLine(repository.Head?.Name);
```

既定では作業ファイルを展開しません。チェックアウトするには、`CloneStructureAsync` の第3引数に `new CloneOptions { Checkout = true }` を指定します。

`await Repository.Factory.FetchAsync(path)` で差分を取得できるのは、GitReader.Fetchでクローンしたリポジトリだけです。
ローカルブランチと作業ファイルは変わりません。リポジトリを開き直すと、更新後のリモート追跡ブランチを参照できます。

----

## サンプルコード (その他)

### SHA-1 と SHA-256 のオブジェクト ID を扱う

`Hash` はコミット、ツリー、blob、タグの ID とハッシュ方式を保持します。
`Hash.Parse` と `Hash.TryParse` は、16進数の文字列が40桁なら SHA-1、64桁なら SHA-256 と判定します。
`Hash(byte[])` と `byte[]` からの暗黙変換に渡せる配列の長さは、SHA-1 では20バイト、SHA-256 では32バイトです。

外部から受け取ったコミット ID を検索するときは、`repository.ObjectFormat` を指定すると、桁数がリポジトリの方式に合うかも確認できます。

```csharp
using var repository = await Repository.Factory.OpenStructureAsync(path);
if (Hash.TryParse(input, repository.ObjectFormat, out var id))
{
    var commit = await repository.GetCommitAsync(id);
    if (commit != null)
    {
        Hash targetHash = commit.Hash;
        Console.WriteLine($"{targetHash.Format} ({targetHash.ByteLength}) {targetHash}");
    }
}
```

`GetCommitAsync` に異なる方式の ID を渡すと `ArgumentException` が発生します。
方式が一致していてもコミットが見つからない場合は `null` が返ります。

### Signature構造体の操作

```csharp
// 名前、メールアドレス、日時を指定してSignatureを作成
var sig = new Signature("John Doe", "john@example.com", DateTimeOffset.Now);

// 名前と日時のみを指定してSignatureを作成（メールアドレスなし）
var sigWithoutEmail = new Signature("Jane Doe", DateTimeOffset.Now);

// Gitの生フォーマットからSignatureを解析
var rawSignature = "John Doe <john@example.com> 1234567890 +0900";
var parsedSig = Signature.Parse(rawSignature);

// エラーハンドリング付きで解析を試行
if (Signature.TryParse(rawSignature, out Signature sig2))
{
    Console.WriteLine($"Name: {sig2.Name}");
    Console.WriteLine($"Email: {sig2.MailAddress}");
    Console.WriteLine($"Date: {sig2.Date}");
}

// "John Doe <john@example.com>"
Console.WriteLine($"Git author format: {sig.ToGitAuthorString()}");
// "John Doe <john@example.com> 1234567890 +0900"
Console.WriteLine($"Git raw format: {parsedSig.RawFormat}");

// Signatureを分解
var (name, email, date) = sig;
```

### リモートリポジトリURLの列挙

```csharp
foreach (KeyValuePair<string, string> entry in repository.RemoteUrls)
{
    Console.WriteLine($"Remote: Name={entry.Key}, Url={entry.Value}");
}
```

### Globクラス

`Glob` クラスは、 ".gitignore" のグロブパターンを解析する機能を提供します。
これは、おおよそglibcの `fnmatch()` 関数と同等の実装です。

```csharp
// パスがパターンにマッチするかチェック
var path = "src/Program.cs";
bool matches = Glob.IsMatch(path, "*.cs");
Console.WriteLine($"Matches: {matches}"); // True

// 複数の除外パターンでフィルタを作成
GlobFilter filter = Glob.CreateExcludeFilter("*.log", "*.tmp", "bin/", "obj/");

// 一般的な除外パターンを取得
GlobFilter commonFilter = Glob.GetCommonIgnoreFilter();

// 複数のフィルタを組み合わせ。先頭から順に適用されることに注意。
GlobFilter combinedFilter = Glob.Combine(filter, commonFilter);

// フィルタを適用してファイルをチェック
GlobFilterStates filterResult = Glob.ApplyFilter(combinedFilter, "debug.log");
Console.WriteLine($"Filter result: {filterResult}"); // Exclude

// すべてのファイルを除外するフィルタ
GlobFilter excludeAllFilter = Glob.GetExcludeAllFilter();
```

以下のメソッドを使用して、".gitignore"を読み取ってグロブフィルターを生成することができます:

```csharp
// .gitignoreファイルからフィルタを作成
using var stream = File.OpenRead(".gitignore");
GlobFilter filter1 = await Glob.CreateExcludeFilterFromGitignoreAsync(stream, ct);

// TextReaderから.gitignoreフィルタを作成
using var reader = File.OpenText(".gitignore");
GlobFilter filter2 = await Glob.CreateExcludeFilterFromGitignoreAsync(reader, ct);

// 文字列の配列から.gitignoreフィルタを作成
var gitignoreLines = new[] { "*.log", "bin/", "obj/", "# コメント", "" };
GlobFilter filter3 = Glob.CreateExcludeFilterFromGitignore(gitignoreLines);
```

`GetCommonIgnoreFilter()`で得られるルールは、以下の通りです:

|種類|パターン|
|:----|:----|
|Build outputs|"bin/", "obj/", "build/", "out/", "target/", "dist/"|
|Dependencies|"node_modules/", "packages/", "vendor/"|
|Log files|"*.log", "logs/"|
|Temporary files|"*.tmp", "*.temp", "*.swp", "*.bak", "*~"|
|IDE files|".vs/", ".vscode/", ".idea/", "*.suo", "*.user"|
|OS files|".DS_Store", "Thumbs.db", "Desktop.ini"|
|Version control files|"*.orig", "*.rej"|

公式のGitでは、何ら標準的なパターンを定義していない（強制的に除外される".git"を除く）ので、このルールは有用ではないかもしれません。

注意: `Glob` クラスは、パスの形式をPOSIXパス形式と仮定します。つまり、「バックスラッシュ」文字は、ディレクトリ名やファイル名の一部です。
GitReaderがワーキングディレクトリを探索するときは、Windows環境かどうかに応じてバックスラッシュ文字をスラッシュ文字に置き換えます。
この処理は、`StandardFileSystem.ToPosixPath()`メソッドで行っています。

----

## その他

### 読み取れるリポジトリの形式

開発版の GitReader はリポジトリを開くときに Git の設定からオブジェクト ID の方式と参照の保存形式を判別します。
4種類すべてで、個別に保存したオブジェクトと pack に格納したオブジェクトを同じ API で読み取れます。

| オブジェクト ID | `files`（個別ファイルと `packed-refs`） | `reftable`（バイナリテーブル） |
|---|---|---|
| SHA-1 | 読み取り可能 | 読み取り可能 |
| SHA-256 | 読み取り可能 | 読み取り可能 |

未対応の形式や格納先を指定したリポジトリを開くと、`NotSupportedException` のメッセージに設定名と値が表示されます。
形式の設定に矛盾がある場合や、reftable の破損を検出した場合は `InvalidDataException` が発生します。
`extensions.compatObjectFormat` による SHA-1 と SHA-256 の相互変換には対応していません。

### 従来の `Hash` からの移行

`Hash` の構造が変わったため、GitReader を利用するアプリケーションやライブラリを再ビルドしてください。

- ID の長さを調べるには、従来の `Hash.Size` を `hash.ByteLength` に置き換えてください。
- 大きなバッファから ID を取り出すには、`new Hash(buffer, offset, repository.ObjectFormat)` で開始位置と方式を指定してください。
- `default(Hash)` は方式が未設定の値です。`Hash.Zero(repository.ObjectFormat)` は指定した方式のゼロ ID を返します。参照の更新履歴（reflog）で新規作成を調べるには `PrimitiveReflogEntry` の `Old.IsZero` を使います。

> reftable 実装の不具合は 2.0 のリリースまで引き続き修正します。リリース後は 2.0 のみが修正の対象です。

[Git 2.50.1](https://github.com/git/git/blob/v2.50.1/refs/reftable-backend.c#L313) は参照の更新履歴（reflog）に時差を符号付きの時分（HHMM）で記録します。
[reftable の仕様](https://git-scm.com/docs/reftable)で定める分単位の値と区別できない場合、GitReader は分として読み取るため、元の時差と異なることがあります。

## License

Apache-v2

## History

* [英語READMEを参照してください](./README.md#history)
